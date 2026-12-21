using Microsoft.EntityFrameworkCore.Storage;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Data;

/// <summary>A row about to be saved or just saved, with what happens to it; what table event subscribers receive.</summary>
public sealed record EntityChange(TableEntity Entity, EntityState State);

/// <summary>
/// Publishes table events (<c>OnBeforeInsert</c>, <c>OnAfterModify</c>…) to extension subscribers.
/// Implemented by the runtime; without it (data tests) there are no events.
/// </summary>
public interface IEntityEventDispatcher
{
    /// <summary>Before writing, after the entity hooks have run; a subscriber can change the rows.</summary>
    Task BeforeSaveAsync(PlatformDbContext context, IReadOnlyList<EntityChange> changes, CancellationToken cancellationToken);

    /// <summary>After writing, inside the same transaction.</summary>
    Task AfterSaveAsync(PlatformDbContext context, IReadOnlyList<EntityChange> changes, CancellationToken cancellationToken);

    /// <summary>The <c>OnBeforeRename</c> (<paramref name="before"/>) and <c>OnAfterRename</c> events of a row being renamed.</summary>
    Task RenameAsync(PlatformDbContext context, TableEntity entity, bool before, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// The isolated "after" subscribers (<c>Isolated = true</c>) of a save, once it and the saves its other subscribers
    /// caused are written; each runs protected, so its failure is undone without failing the save.
    /// </summary>
    Task AfterSaveIsolatedAsync(PlatformDbContext context, IReadOnlyList<EntityChange> changes, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Whether <see cref="AfterSaveIsolatedAsync"/> has anything to run for these changes.</summary>
    bool HasIsolatedSubscribers(PlatformDbContext context, IReadOnlyList<EntityChange> changes) => false;
}

/// <summary>The "after" subscribers of a save keep feeding back into each other (<c>DF0380</c>); the transaction is rolled back.</summary>
public sealed class SaveCascadeException(string message) : PlatformException(message);

/// <summary>
/// Before saving, walks the <c>ChangeTracker</c>: fills in system fields and calls <c>OnInsert</c>,
/// <c>OnModify</c> and <c>OnDelete</c> on each <see cref="TableEntity"/>. An exception from a hook aborts the save.
/// In per-company tables, a new row without a company is assigned the context's current company; with no company in the
/// session (a job, the admin center) the row must already carry one. Table extension rows attached to a row
/// (<see cref="TableEntity.AttachedExtensions"/>) are saved with it. Afterwards, publishes table events to
/// subscribers (before and after writing), which run inside the same transaction.
/// </summary>
public sealed class EntityHooksInterceptor(ICurrentUser currentUser, TimeProvider time, IEntityEventDispatcher? events = null) : SaveChangesInterceptor
{
    // What was saved in each context, for the "after" events; the weak table does not keep contexts alive.
    private readonly ConditionalWeakTable<DbContext, List<EntityChange>> _pending = [];

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        SyncOverAsync.Run(() => BeforeAsync(eventData.Context!, CancellationToken.None));
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await BeforeAsync(eventData.Context!, cancellationToken);
        return result;
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        SyncOverAsync.Run(async () =>
        {
            await ChangeLogSavedAsync(eventData.Context!, CancellationToken.None);
            await AfterAsync(eventData.Context!, CancellationToken.None);
        });
        return result;
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        await ChangeLogSavedAsync(eventData.Context!, cancellationToken);
        await AfterAsync(eventData.Context!, cancellationToken);
        return result;
    }

    /// <summary>
    /// This save's change log entries are already written: they wait for the commit of the current transaction
    /// (<see cref="ChangeLogTransactionInterceptor"/>) or, with no open transaction (EF used its own and already committed), go to the queue.
    /// </summary>
    private static async ValueTask ChangeLogSavedAsync(DbContext context, CancellationToken cancellationToken)
    {
        if (context is not PlatformDbContext platform) return;
        ChangeLogCapture.Promote(platform);
        if (context.Database.CurrentTransaction is null)
            await ChangeLogCapture.FlushAsync(platform, cancellationToken);
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData) => Forget(eventData.Context!);

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Forget(eventData.Context!);
        return Task.CompletedTask;
    }

    private void Forget(DbContext context)
    {
        _pending.Remove(context);
        if (context is PlatformDbContext platform) ChangeLogCapture.Discard(platform, pending: false);
        (context as PlatformDbContext)?.Originals.Clear();
    }

    private async Task BeforeAsync(DbContext context, CancellationToken cancellationToken)
    {
        // While hooks and subscribers run, their queries do not save pending changes again (PendingChangesQueryProvider).
        using var _ = Saving(context);
        var changes = await ApplyAsync(context, cancellationToken);
        if (events is not null && changes.Count > 0)
            await events.BeforeSaveAsync((PlatformDbContext)context, changes, cancellationToken);
        // After hooks and subscribers, which also write values: the table's rules (IValidations) and the field properties
        // are checked with the final values, and every value they reject is reported at once.
        var broken = context is PlatformDbContext validated ? await CheckValidationsAsync(validated, cancellationToken) : null;
        ApplyFieldRules(context, broken);
        // Relations without a foreign key (conditional) and relation Filters, checked with the final values.
        if (context is PlatformDbContext checkedContext)
            await RelationChecks.BeforeSaveAsync(checkedContext, cancellationToken);
        // The change log compares final and original values in memory; it is written after the commit.
        if (context is PlatformDbContext { ChangeLog: { } sink } platform && sink.IsAvailable(platform.Metadata))
            ChangeLogCapture.Capture(platform, currentUser, time.GetUtcNow());
    }

    /// <summary>
    /// Enforces the table's field properties (<c>[MaxLength]</c>, <c>[NotBlank]</c>, <c>[MinValue]</c>/<c>[MaxValue]</c>,
    /// <c>[DecimalPlaces]</c>) on every save, including from extension code: all fields of a new row, and only the
    /// changed fields of a modified row (an old row that breaks a rule added later can still be edited otherwise).
    /// Rounds decimals and throws <see cref="FieldValidationException"/> with the field; while errors are being collected
    /// (<see cref="ErrorCollector"/>), a <see cref="CollectedErrorsException"/> with every value the save breaks.
    /// </summary>
    private static void ApplyFieldRules(DbContext context, List<UserError>? broken)
    {
        if (context is not PlatformDbContext platform) return;
        foreach (var entry in context.ChangeTracker.Entries<TableEntity>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified)) continue;
            if (platform.Metadata.FindTable(entry.Entity.GetType()) is not { } table) continue;
            foreach (var field in table.Fields)
            {
                if (field.IsSystem || !field.IsStored || !FieldRules.HasRules(field)) continue;
                var property = entry.Property(field.Property.Name);
                if (entry.State == EntityState.Modified && Equals(property.OriginalValue, property.CurrentValue)) continue;
                var value = FieldRules.Normalize(field, property.CurrentValue);
                if (FieldRules.Check(field, value) is { } message)
                {
                    (broken ??= []).Add(new UserError(message) { Record = entry.Entity, Field = field.Key });
                    continue;
                }
                if (!Equals(value, property.CurrentValue)) property.CurrentValue = value;
            }
        }
        // The save cannot go on with a value its column or a rule rejects: it stops with all of them at once.
        if (broken is { Count: > 0 })
        {
            if (broken.Count == 1 && !ErrorCollector.IsCollecting) throw new FieldValidationException(broken[0]);
            throw new CollectedErrorsException(broken);
        }
    }

    /// <summary>
    /// The errors of the table rules (<see cref="IValidations{TEntity}"/>) of the rows being saved: every rule of a new row,
    /// and for a modified row those of the changed fields (its own or its table extensions') and the rules depending on them.
    /// </summary>
    private static async Task<List<UserError>?> CheckValidationsAsync(PlatformDbContext platform, CancellationToken cancellationToken)
    {
        List<UserError>? broken = null;
        foreach (var entry in platform.ChangeTracker.Entries<TableEntity>().ToList())
        {
            if (entry.Entity is TableExtension || entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Unchanged)) continue;
            if (platform.Metadata.FindTable(entry.Entity.GetType()) is not { Validations.Count: > 0 } table) continue;
            List<FieldMetadata>? changed = null;
            if (entry.State != EntityState.Added)
            {
                changed = [.. Modified(entry, table, table)];
                foreach (var extension in entry.Entity.AttachedExtensions)
                {
                    var companion = platform.Entry(extension);
                    if (platform.Metadata.FindTable(extension.GetType()) is not { } owner) continue;
                    if (companion.State == EntityState.Added) changed.AddRange(owner.Fields.Where(f => !f.IsSystem));
                    else changed.AddRange(Modified(companion, table, owner));
                }
                if (changed.Count == 0) continue;
            }
            var rules = FieldValidationRunner.RulesFor(table, changed).ToList();
            if (rules.Count == 0) continue;
            var failures = await FieldValidationRunner.CheckAsync(rules, entry.Entity, platform.Data, null, platform, cancellationToken);
            foreach (var failure in failures.Where(f => f.Severity == Severity.Error))
                (broken ??= []).Add(failure.ToUserError());
        }
        return broken;

        static IEnumerable<FieldMetadata> Modified(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry, TableMetadata table, TableMetadata owner)
            => entry.Properties.Where(p => p.IsModified && !Equals(p.OriginalValue, p.CurrentValue))
                .Select(p => owner.Fields.FirstOrDefault(f => f.Property.Name == p.Metadata.Name))
                .Where(f => f is { IsSystem: false })
                .Select(f => table.FindField(f!.Key) ?? f!);
    }

    private async Task AfterAsync(DbContext context, CancellationToken cancellationToken)
    {
        if (events is null || !_pending.TryGetValue(context, out var changes))
        {
            (context as PlatformDbContext)?.Originals.Clear();
            return;
        }
        _pending.Remove(context);
        if (changes.Count == 0) return;
        using (Saving(context))
            await events.AfterSaveAsync((PlatformDbContext)context, changes, cancellationToken);
        // This save's previous values are no longer needed; the next save takes its own snapshot.
        ((PlatformDbContext)context).Originals.Clear();
        // Whatever an "after" subscriber changed is written too (and publishes its own events); it ends when there are no
        // more changes or, if subscribers feed back endlessly, after MaxCascade rounds with DF0380.
        if (context.ChangeTracker.HasChanges())
        {
            var platform = (PlatformDbContext)context;
            if (platform.CascadeDepth >= MaxCascade)
            {
                var tables = context.ChangeTracker.Entries<TableEntity>().Where(e => e.State is not (EntityState.Unchanged or EntityState.Detached))
                    .Select(e => platform.Metadata.FindTable(e.Entity.GetType())?.Name ?? e.Entity.GetType().Name).Distinct().Order();
                throw new SaveCascadeException(T("The \"after\" event subscribers of {0} keep changing rows after {1} saves in a row, so the transaction is rolled back. A subscriber that modifies the row it receives must stop when there is nothing left to change.",
                    string.Join(", ", tables), MaxCascade) + $" ({HardeningErrors.SaveCascade})");
            }
            platform.CascadeDepth++;
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            finally
            {
                platform.CascadeDepth--;
            }
        }
        // Isolated subscribers last, outside the save: what each one changes is written inside its own protected block.
        // Their saves count as a cascade, so ones that keep triggering each other also stop at MaxCascade.
        var saved = (PlatformDbContext)context;
        if (!events.HasIsolatedSubscribers(saved, changes)) return;
        if (saved.CascadeDepth >= MaxCascade)
            throw new SaveCascadeException(T("The isolated subscribers keep changing rows after {0} saves in a row.", MaxCascade) + $" ({HardeningErrors.SaveCascade})");
        saved.CascadeDepth++;
        try
        {
            await events.AfterSaveIsolatedAsync(saved, changes, cancellationToken);
        }
        finally
        {
            saved.CascadeDepth--;
        }
    }

    /// <summary>Maximum number of chained saves caused by what the "after" subscribers of a single save change.</summary>
    public const int MaxCascade = 10;

    private static SavingScope Saving(DbContext context) => new(context as PlatformDbContext);

    private readonly struct SavingScope : IDisposable
    {
        private readonly PlatformDbContext? _context;

        public SavingScope(PlatformDbContext? context)
        {
            _context = context;
            if (context is not null) context.SavingDepth++;
        }

        public void Dispose()
        {
            if (_context is not null) _context.SavingDepth--;
        }
    }

    private async Task<List<EntityChange>> ApplyAsync(DbContext context, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var user = currentUser.UserId;
        var platform = context as PlatformDbContext;
        var data = platform?.Data;

        // First the table extension rows attached to tracked rows: they need their row's SystemId. Also those of a row
        // without changes of its own (code only touched extension fields): a companion that does not exist yet is
        // inserted, and one that exists but is not tracked is written in full; one already tracked follows its own state.
        foreach (var entry in context.ChangeTracker.Entries<TableEntity>().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Unchanged).ToList())
        {
            var entity = entry.Entity;
            if (entity is TableExtension || entity.AttachedExtensions.Count == 0) continue;
            if (entry.State == EntityState.Added && entity.SystemId == Guid.Empty) entity.SystemId = Guid.CreateVersion7();
            foreach (var extension in entity.AttachedExtensions)
            {
                var companion = context.Entry(extension);
                if (companion.State != EntityState.Detached) continue;
                extension.SystemId = entity.SystemId;
                extension.CompanyName = entity.CompanyName;
                companion.State = extension.IsPersisted ? EntityState.Modified : EntityState.Added;
                // A detached companion is written in full; its original values are the database ones, for the previous value.
                if (extension.IsPersisted && platform is not null && await companion.GetDatabaseValuesAsync(cancellationToken) is { } stored)
                    companion.OriginalValues.SetValues(stored);
            }
        }

        // Snapshot of the saved values before the hooks (which can change the row): the previous value for OriginalAsync.
        if (platform is not null)
            foreach (var entry in context.ChangeTracker.Entries<TableEntity>().Where(e => e.State is EntityState.Modified or EntityState.Deleted))
                platform.Originals.AddOrUpdate(entry.Entity, entry.OriginalValues.Clone());

        var changes = new List<EntityChange>();
        // Hooks can touch other entities, so take a snapshot before iterating.
        foreach (var entry in context.ChangeTracker.Entries<TableEntity>().ToList())
        {
            var entity = entry.Entity;
            switch (entry.State)
            {
                case EntityState.Added:
                    if (entity.SystemId == Guid.Empty) entity.SystemId = Guid.CreateVersion7();
                    if (platform?.Metadata.FindTable(entity.GetType()) is { DataPerCompany: true } && string.IsNullOrEmpty(entity.CompanyName))
                        entity.CompanyName = platform.CurrentCompany ?? throw new PlatformException(T("A row of '{0}' needs a company and the session has none.", entity.GetType().Name));
                    entity.SystemCreatedAt = now;
                    entity.SystemCreatedBy = user;
                    entity.SystemModifiedAt = now;
                    entity.SystemModifiedBy = user;
                    if (platform?.Numbering is { } numbering && platform.Metadata.FindTable(entity.GetType()) is { } numbered && numbered.BusinessKey.Any(f => f.NumberSeries is not null))
                        await numbering.BeforeInsertAsync(platform, entity, numbered, cancellationToken);
                    await HookAsync(platform, entity, () => data is null ? Sync(entity.OnInsert) : entity.OnInsertAsync(data, cancellationToken));
                    if (entity is TableExtension added) added.IsPersisted = true;
                    changes.Add(new EntityChange(entity, EntityState.Added));
                    break;
                case EntityState.Modified:
                    entity.SystemModifiedAt = now;
                    entity.SystemModifiedBy = user;
                    entry.Property(nameof(TableEntity.SystemCreatedAt)).IsModified = false;
                    entry.Property(nameof(TableEntity.SystemCreatedBy)).IsModified = false;
                    await HookAsync(platform, entity, () => data is null ? Sync(entity.OnModify) : entity.OnModifyAsync(data, cancellationToken));
                    changes.Add(new EntityChange(entity, EntityState.Modified));
                    break;
                case EntityState.Deleted:
                    await HookAsync(platform, entity, () => data is null ? Sync(entity.OnDelete) : entity.OnDeleteAsync(data, cancellationToken));
                    changes.Add(new EntityChange(entity, EntityState.Deleted));
                    break;
            }
        }

        // Attachments of deleted rows are deleted with them, in the same transaction.
        if (platform?.Attachments is { } attachments && changes.Where(c => c.State == EntityState.Deleted && c.Entity is not TableExtension).Select(c => c.Entity).ToList() is { Count: > 0 } deleted)
            await attachments.OnDeletingAsync(platform, deleted, cancellationToken);

        if (events is not null && changes.Count > 0)
        {
            if (_pending.TryGetValue(context, out var pending)) pending.AddRange(changes);
            else _pending.Add(context, [.. changes]);
        }
        return changes;
    }

    /// <summary>
    /// Renames a saved row: sets the new key, runs <c>OnBeforeRename</c>, <see cref="TableEntity.OnRenameAsync"/>,
    /// changes the key in the database (foreign keys carry it with <c>ON UPDATE CASCADE</c>, and conditional relations
    /// are updated here, in the row's company) and runs <c>OnAfterRename</c>, all in the context's transaction (its own if
    /// there is none). It does not go through <c>OnModify</c>. Pending changes in the context are saved first.
    /// </summary>
    public async Task RenameAsync(PlatformDbContext context, TableEntity entity, IReadOnlyList<object?> newKey, CancellationToken cancellationToken = default)
    {
        var table = context.Metadata.FindTable(entity.GetType()) ?? throw new PlatformException($"'{entity.GetType().Name}' is not a table of an installed extension.");
        if (!table.AllowRename)
            throw new PlatformException(T("{0} cannot be renamed.", table.Caption));
        if (context.SavingDepth > 0 || context.ValidatingDepth > 0)
            throw new PlatformException(T("A record cannot be renamed while records are being saved or a field is being validated."));
        var keys = table.BusinessKey.ToList();
        if (newKey.Count != keys.Count)
            throw new ArgumentException($"The key of {table.Caption} has {keys.Count} field(s) ({string.Join(", ", keys.Select(f => f.Caption))}) and {newKey.Count} value(s) were given.", nameof(newKey));
        if (CodeFrame.Current is { } frame && frame.Db == context) frame.Require(entity.GetType(), Security.TablePermission.Modify);
        var entry = context.Entry(entity);
        if (entry.State is EntityState.Added or EntityState.Detached or EntityState.Deleted)
            throw new PlatformException(T("Only a saved record can be renamed."));
        // Pending changes (including the row's own) are written first: the rename only changes the key.
        if (context.ChangeTracker.HasChanges()) await context.SaveChangesAsync(cancellationToken);

        var values = new object?[keys.Count];
        for (var i = 0; i < keys.Count; i++)
        {
            var value = FieldRules.Apply(keys[i], newKey[i]);
            if (value is null or "")
                throw new FieldValidationException(keys[i].Key, T("{0} must have a value.", keys[i].Caption));
            values[i] = value;
        }
        var oldKey = keys.Select(k => k.GetValue(entity)).ToArray();
        if (oldKey.SequenceEqual(values)) return;
        if (await KeyExistsAsync(context, table, entity, keys, values, cancellationToken))
            throw new PlatformException(T("{0} '{1}' already exists.", table.Caption, string.Join(" · ", values)));

        var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(cancellationToken) : null;
        var version = entry.Property<uint>(Version).CurrentValue;
        var modifiedAt = entity.SystemModifiedAt;
        var modifiedBy = entity.SystemModifiedBy;
        var original = entry.OriginalValues.Clone();
        // The row leaves the change tracker while its key changes (EF Core does not allow changing a tracked row's key).
        entry.State = EntityState.Detached;
        context.Originals.AddOrUpdate(entity, original);
        var renamed = false;
        try
        {
            using (Saving(context))
            {
                for (var i = 0; i < keys.Count; i++) keys[i].SetValue(entity, values[i]);
                entity.SystemModifiedAt = time.GetUtcNow();
                entity.SystemModifiedBy = currentUser.UserId;
                if (events is not null) await events.RenameAsync(context, entity, before: true, cancellationToken);
                await HookAsync(context, entity, () => entity.OnRenameAsync(context.Data, cancellationToken));
                // Hooks may have adjusted the new key; the one the row has now is what counts.
                for (var i = 0; i < keys.Count; i++)
                    if (keys[i].GetValue(entity) is null or "")
                        throw new FieldValidationException(keys[i].Key, T("{0} must have a value.", keys[i].Caption));
                version = await UpdateKeyAsync(context, table, entity, keys, version, cancellationToken);
                renamed = true;
                await UpdateConditionalReferencesAsync(context, table, entity, keys, oldKey, cancellationToken);
            }
            // Back into the change tracker with the new key and version, as if just read.
            Reattach(context, entity, version);
            using (Saving(context))
                if (events is not null) await events.RenameAsync(context, entity, before: false, cancellationToken);
            ChangeLogCapture.CaptureRename(context, currentUser, entity.SystemModifiedAt, table, entity, [.. keys.Select((k, i) => (k, oldKey[i])).Where(c => !Equals(c.k.GetValue(entity), c.Item2))]);
            if (owned is not null) await owned.CommitAsync(cancellationToken);
        }
        catch
        {
            if (owned is not null) await owned.RollbackAsync(CancellationToken.None);
            if (!renamed || owned is not null)
            {
                // The row goes back to its key and version: nothing changed in the database (or it was undone).
                if (context.Entry(entity).State != EntityState.Detached) context.Entry(entity).State = EntityState.Detached;
                for (var i = 0; i < keys.Count; i++) keys[i].SetValue(entity, oldKey[i]);
                entity.SystemModifiedAt = modifiedAt;
                entity.SystemModifiedBy = modifiedBy;
                Reattach(context, entity, original.GetValue<uint>(Version));
            }
            throw;
        }
        finally
        {
            context.Originals.Remove(entity);
            if (owned is not null) await owned.DisposeAsync();
        }
    }

    private const string Version = "xmin";

    /// <summary>The row goes back into the change tracker unchanged, with its version (the shadow property is lost when detached).</summary>
    private static void Reattach(PlatformDbContext context, TableEntity entity, uint version)
    {
        var entry = context.Entry(entity);
        entry.State = EntityState.Unchanged;
        entry.Property<uint>(Version).CurrentValue = version;
        entry.State = EntityState.Unchanged;
    }

    /// <summary>Whether another row already has that key (in the row's company, for a per-company table).</summary>
    private static async Task<bool> KeyExistsAsync(PlatformDbContext context, TableMetadata table, TableEntity entity, List<FieldMetadata> keys, object?[] values, CancellationToken cancellationToken)
    {
        var filters = keys.Select((k, i) => new Querying.ListFilter(k.Property.Name, Querying.ListOperator.Equals, values[i])).ToList();
        if (table.DataPerCompany) filters.Add(new Querying.ListFilter(nameof(TableEntity.CompanyName), Querying.ListOperator.Equals, entity.CompanyName));
        var query = (IQueryable<TableEntity>)Querying.TableQuery.Where(context.Query(table), table, filters, DateTimeOffset.UtcNow);
        return await query.AnyAsync(cancellationToken);
    }

    /// <summary>
    /// <c>UPDATE … SET key = new WHERE system_id = … AND xmin = version RETURNING xmin</c>: the version checks that nobody
    /// changed the row since it was read. Returns the new version.
    /// </summary>
    private static async Task<uint> UpdateKeyAsync(PlatformDbContext context, TableMetadata table, TableEntity entity, List<FieldMetadata> keys, uint version, CancellationToken cancellationToken)
    {
        var entityType = context.Model.FindEntityType(table.ClrType)!;
        object? Provider(FieldMetadata field, object? value)
        {
            var converter = entityType.FindProperty(field.Property.Name)?.GetTypeMapping().Converter;
            return converter is null || value is null ? value : converter.ConvertToProvider(value);
        }
        static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";
        var modifiedAt = table.Fields.First(f => f.Property.Name == nameof(TableEntity.SystemModifiedAt));
        var modifiedBy = table.Fields.First(f => f.Property.Name == nameof(TableEntity.SystemModifiedBy));
        var systemId = table.Fields.First(f => f.Property.Name == nameof(TableEntity.SystemId));
        var connection = (Npgsql.NpgsqlConnection)context.Database.GetDbConnection();
        await using var command = new Npgsql.NpgsqlCommand { Connection = connection, Transaction = (Npgsql.NpgsqlTransaction?)context.Database.CurrentTransaction?.GetDbTransaction() };
        var sets = new List<string>();
        for (var i = 0; i < keys.Count; i++)
        {
            sets.Add($"{Quote(keys[i].Name)} = @k{i}");
            command.Parameters.AddWithValue($"k{i}", Provider(keys[i], keys[i].GetValue(entity)) ?? DBNull.Value);
        }
        sets.Add($"{Quote(modifiedAt.Name)} = @at");
        sets.Add($"{Quote(modifiedBy.Name)} = @by");
        command.Parameters.AddWithValue("at", entity.SystemModifiedAt);
        command.Parameters.AddWithValue("by", entity.SystemModifiedBy);
        command.Parameters.AddWithValue("id", entity.SystemId);
        command.Parameters.AddWithValue("version", version.ToString(System.Globalization.CultureInfo.InvariantCulture));
        command.CommandText = $"UPDATE {Quote(table.Schema)}.{Quote(table.Name)} SET {string.Join(", ", sets)} WHERE {Quote(systemId.Name)} = @id AND xmin::text = @version RETURNING xmin::text";
        object? result;
        try
        {
            result = await command.ExecuteScalarAsync(cancellationToken);
        }
        catch (Npgsql.PostgresException e) when (e.SqlState == Npgsql.PostgresErrorCodes.UniqueViolation)
        {
            throw new PlatformException(T("{0} '{1}' already exists.", table.Caption, string.Join(" · ", keys.Select(k => k.GetValue(entity)))));
        }
        if (result is not string text)
            throw new DbUpdateConcurrencyException(T("Someone else changed or deleted the record after you opened it."));
        return uint.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The conditional relations pointing to the row (no foreign key carries them): rows whose field had the
    /// previous key and whose <c>When</c> selects this table move to the new one, in the row's company.
    /// </summary>
    private static async Task UpdateConditionalReferencesAsync(PlatformDbContext context, TableMetadata table, TableEntity entity, List<FieldMetadata> keys, object?[] oldKey, CancellationToken cancellationToken)
    {
        // Only references to a unique target follow the row: with a value several rows share, it is unknown which one they meant.
        foreach (var reference in table.ConditionalReferences.Where(r => r.Relation.IsUnique))
        {
            var index = keys.IndexOf(reference.Relation.Field);
            if (index < 0 || Equals(oldKey[index], keys[index].GetValue(entity)) || oldKey[index] is null) continue;
            // Look up with the previous key: the row already has the new one.
            if (RelationChecks.Referencing(context, reference, oldKey[index]!, entity, f => keys.IndexOf(f) is var i and >= 0 ? oldKey[i] : f.GetValue(entity)) is not { } referencing) continue;
            await (Task<int>)SetMethod.MakeGenericMethod(reference.Source.ClrType, reference.Field.ClrType)
                .Invoke(null, [referencing, reference.Field.Property.Name, keys[index].GetValue(entity), cancellationToken])!;
        }
    }

    private static readonly System.Reflection.MethodInfo SetMethod = typeof(EntityHooksInterceptor).GetMethod(nameof(SetAsync), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

    private static Task<int> SetAsync<TEntity, TValue>(IQueryable<TableEntity> query, string property, object? value, CancellationToken cancellationToken) where TEntity : TableEntity
        => ((IQueryable<TEntity>)query).ExecuteUpdateAsync(s => s.SetProperty(e => EF.Property<TValue>(e, property), (TValue)value!), cancellationToken);

    /// <summary>A table hook runs with the acting user's permissions plus the indirect ones the table declares.</summary>
    private static async Task HookAsync(PlatformDbContext? platform, TableEntity entity, Func<Task> hook)
    {
        var frame = platform is null ? null : CodeFrame.EnterTable(platform, entity.GetType());
        if (frame is null)
        {
            await hook();
            return;
        }
        try
        {
            await hook();
            frame.Check();
        }
        finally
        {
            frame.Dispose();
        }
    }

    private static Task Sync(Action hook)
    {
        hook();
        return Task.CompletedTask;
    }
}
