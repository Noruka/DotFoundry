#pragma warning disable EF1001 // EntityQueryProvider.CreateQuery (see PendingChangesQueryProvider).
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Data;

/// <summary>
/// The <see cref="IDataContext"/> extension code sees (actions, subscribers, jobs, table hooks): the
/// <see cref="PlatformDbContext"/> of its unit of work. Its queries see pending changes: before running one, rows
/// added, modified or deleted but not yet written are saved inside the same transaction (<see cref="PendingChangesQueryProvider"/>).
/// </summary>
public sealed class DataContext(PlatformDbContext context) : IDataContext
{
    private PendingChangesQueryProvider? _provider;

    public PlatformDbContext Context => context;

    public IQueryable<TEntity> Query<TEntity>() where TEntity : TableEntity
    {
        // Extension code reads with the acting user's permissions plus its indirect permissions.
        if (CodeFrame.Current is { } frame && frame.Db == context) frame.Require(typeof(TEntity), Security.TablePermission.Read);
        _provider ??= new PendingChangesQueryProvider(context);
        // A query row: a single SQL statement over its tables, untracked.
        if (context.Metadata.FindTable(typeof(TEntity)) is { IsQuery: true } queryTable)
            return _provider.CreateQuery<TEntity>(QueryExpressions.Build(context, queryTable, null).Expression);
        // A metadata table is computed in memory from the model; any other virtual table is only read through its source.
        if (context.Metadata.FindTable(typeof(TEntity)) is { IsVirtual: true } virtualTable)
            return MetadataTables.Rows(context.Metadata, typeof(TEntity)) is { } rows
                ? rows.Cast<TEntity>().AsQueryable()
                : throw new PlatformException(T("{0} is a virtual table: its rows come from its page's source and cannot be queried from code.", typeof(TEntity).Name) + $" ({MetadataErrorCodes.VirtualTableNotQueryable})");
        var query = _provider.CreateQuery<TEntity>(context.Set<TEntity>().AsQueryable().Expression);
        // A table locked with LockTable: every read locks for the rest of the transaction.
        return IsLocked(typeof(TEntity)) ? query.ForUpdate() : query;
    }

    public IQueryable<TRow> Query<TRow>(Action<Queries.QueryFilters<TRow>> filters) where TRow : Queries.QueryRow
    {
        ArgumentNullException.ThrowIfNull(filters);
        var table = context.Metadata.FindTable(typeof(TRow)) is { IsQuery: true } found ? found
            : throw new ArgumentException($"{typeof(TRow).Name} is not the row of an installed query.", nameof(filters));
        if (CodeFrame.Current is { } frame && frame.Db == context) frame.Require(typeof(TRow), Security.TablePermission.Read);
        var set = new Queries.QueryFilters<TRow>();
        filters(set);
        // Filter field filters apply before grouping; column filters after (same as the list filter).
        var columns = new List<ListFilter>();
        var flow = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (property, text) in set.Values)
        {
            var field = table.Field(property);
            if (field.IsFlowFilter) flow[field.Key] = text;
            else columns.Add(ListFilter.Of(field.Key, text));
        }
        var now = DateTimeOffset.UtcNow;
        var rows = QueryExpressions.Build(context, table, new FlowScope(now, flow));
        if (columns.Count > 0) rows = TableQuery.Where(rows, table, columns, now);
        _provider ??= new PendingChangesQueryProvider(context);
        return _provider.CreateQuery<TRow>(rows.Expression);
    }

    /// <summary>A query row cannot be added, deleted or saved (<c>DF0277</c>).</summary>
    private void RejectQueryRow(TableEntity entity)
    {
        if (entity is Queries.QueryRow || context.Metadata.FindTable(entity.GetType()) is { IsQuery: true })
            throw new PlatformException(T("{0} is the row of a query; a query is read-only.", entity.GetType().Name) + " (DF0277)");
    }

    private bool IsLocked(Type type) => context.LockedTables.Count > 0 && context.Database.CurrentTransaction is not null && context.LockedTables.Contains(type);

    public void LockTable<TEntity>() where TEntity : TableEntity => context.LockedTables.Add(typeof(TEntity));

    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        if (context.SavingDepth > 0)
            throw new PlatformException(T("You cannot commit while records are being saved (in OnInsert, OnModify, OnDelete or a table event subscriber)."));
        if (context.ValidatingDepth > 0)
            throw new PlatformException(T("You cannot commit while a field is being validated."));
        if (context.ProtectedDepth > 0)
            throw new PlatformException(T("You cannot commit inside protected work (TryRunAsync): it could no longer be undone if it failed.") + $" ({ProtectedExecutionErrors.CommitInProtectedWork})");
        if (context.CommitDenied is { } reason)
            throw new PlatformException(reason);
        var owner = context.TransactionOwner ?? throw new PlatformException(T("There is no transaction to commit here."));
        if (CodeFrame.Current is { } frame && frame.Db == context) frame.Check();
        await owner.CommitAsync(cancellationToken);
        context.LockedTables.Clear();
        context.Committed = true;
    }

    public Task<RunResult> TryRunAsync(Func<Task> work, CancellationToken cancellationToken = default)
        => ProtectedWork.RunAsync(context, work, cancellationToken);

    public async Task ValidateAsync<TEntity, TValue>(TEntity entity, System.Linq.Expressions.Expression<Func<TEntity, TValue>> field, TValue value, CancellationToken cancellationToken = default) where TEntity : TableEntity
    {
        ArgumentNullException.ThrowIfNull(entity);
        var body = field.Body is System.Linq.Expressions.UnaryExpression { NodeType: System.Linq.Expressions.ExpressionType.Convert } convert ? convert.Operand : field.Body;
        if (body is not System.Linq.Expressions.MemberExpression { Member: System.Reflection.PropertyInfo property } member || member.Expression != field.Parameters[0])
            throw new ArgumentException($"'{field}' is not a field of {typeof(TEntity).Name}: use x => x.Field.", nameof(field));
        var table = context.Metadata.FindTable(entity.GetType()) ?? TableOf<TEntity>();
        var metadata = table.Fields.FirstOrDefault(f => f.Property.Name == property.Name)
            ?? throw new ArgumentException($"'{property.Name}' is not a field of {table.Caption}.", nameof(field));
        var validation = context.FieldValidation ?? throw new PlatformException(T("Fields cannot be validated here."));
        await validation.ValidateAsync(context, entity, metadata, value, cancellationToken);
    }

    public async Task<ValidationResult> CheckAsync<TEntity>(TEntity entity, CancellationToken cancellationToken = default) where TEntity : TableEntity
    {
        ArgumentNullException.ThrowIfNull(entity);
        var table = context.Metadata.FindTable(entity.GetType()) ?? TableOf<TEntity>();
        if (table.IsExtension)
            throw new ArgumentException($"Check the row of {table.Extends!.Caption}; its rules include those of its table extensions.", nameof(entity));
        var failures = await FieldValidationRunner.CheckAsync(FieldValidationRunner.RulesFor(table, null), entity, this, null, context, cancellationToken);
        return new ValidationResult(
            [.. failures.Where(f => f.Severity == Severity.Error).Select(f => f.ToUserError())],
            [.. failures.Where(f => f.Severity == Severity.Warning).Select(f => f.ToUserError())]);
    }

    public Task CalcFieldsAsync<TEntity>(TEntity entity, params System.Linq.Expressions.Expression<Func<TEntity, object?>>[] fields) where TEntity : TableEntity
    {
        ArgumentNullException.ThrowIfNull(entity);
        return CalcFieldsAsync((IReadOnlyList<TEntity>)[entity], fields);
    }

    public async Task CalcFieldsAsync<TEntity>(IReadOnlyList<TEntity> entities, params System.Linq.Expressions.Expression<Func<TEntity, object?>>[] fields) where TEntity : TableEntity
    {
        ArgumentNullException.ThrowIfNull(entities);
        if (entities.Count == 0) return;
        var table = TableOf<TEntity>();
        var wanted = fields.Length == 0 ? [.. table.Fields.Where(f => f.IsCalculated)] : fields.Select(f => CalculatedField(table, f)).Distinct().ToList();
        // What the acting user cannot read is left uncalculated, same as in the list.
        if (CodeFrame.Current is { } frame && frame.Db == context)
            wanted = [.. wanted.Where(f => f.CalculationSources().All(source => frame.Granted(source.ClrType).HasFlag(Security.TablePermission.Read)))];

        var inQuery = wanted.Where(f => f.IsSqlCalculated).ToList();
        if (inQuery.Count > 0)
        {
            // Unwritten new rows are written first, as in any query from code.
            if (context.SavingDepth == 0 && context.ChangeTracker.HasChanges())
                await context.SaveChangesAsync();
            var ids = entities.Select(e => (object)e.SystemId).Distinct().ToArray();
            var source = TableQuery.Where(context.Query(table), table, [new ListFilter(nameof(TableEntity.SystemId), ListOperator.In, ids)], DateTimeOffset.UtcNow);
            var tracking = context.ChangeTracker.QueryTrackingBehavior;
            context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
            IReadOnlyList<TableEntity> rows;
            try { rows = await FlowFields.LoadAsync(source, table, context.Query, inQuery.Contains, _ => false); }
            finally { context.ChangeTracker.QueryTrackingBehavior = tracking; }
            var byId = rows.ToDictionary(r => r.SystemId);
            foreach (var entity in entities)
            {
                if (!byId.TryGetValue(entity.SystemId, out var row)) continue;
                foreach (var field in inQuery) field.SetValue(entity, field.GetValue(row));
            }
        }
        var inMemory = table.MemoryComputedFields.Where(wanted.Contains).ToList();
        if (inMemory.Count > 0 && context.ComputedFields is { } evaluator)
            await evaluator.EvaluateAsync(context, table, [.. entities], inMemory, CancellationToken.None);
    }

    private static FieldMetadata CalculatedField<TEntity>(TableMetadata table, System.Linq.Expressions.Expression<Func<TEntity, object?>> field)
    {
        var body = field.Body is System.Linq.Expressions.UnaryExpression { NodeType: System.Linq.Expressions.ExpressionType.Convert } convert ? convert.Operand : field.Body;
        if (body is not System.Linq.Expressions.MemberExpression { Member: System.Reflection.PropertyInfo property } member || member.Expression != field.Parameters[0])
            throw new ArgumentException($"'{field}' is not a field of {typeof(TEntity).Name}: use x => x.Field.", nameof(field));
        return table.Fields.FirstOrDefault(f => f.Property.Name == property.Name && f.IsCalculated)
            ?? throw new ArgumentException($"'{property.Name}' is not a calculated field of {table.Caption}.", nameof(field));
    }

    public async Task RenameAsync<TEntity>(TEntity entity, params object?[] newKey) where TEntity : TableEntity
    {
        ArgumentNullException.ThrowIfNull(entity);
        var table = context.Metadata.FindTable(entity.GetType()) ?? TableOf<TEntity>();
        var keys = table.BusinessKey.ToList();
        if (newKey.Length != keys.Count)
            throw new ArgumentException($"The key of {table.Caption} has {keys.Count} field(s) ({string.Join(", ", keys.Select(f => f.Caption))}) and {newKey.Length} value(s) were given.", nameof(newKey));
        var hooks = context.Hooks ?? throw new PlatformException(T("Records cannot be renamed here."));
        await hooks.RenameAsync(context, entity, [.. keys.Select((field, i) => Normalize(newKey[i], field.ClrType, field.Enum))]);
    }

    public void Add<TEntity>(TEntity entity) where TEntity : TableEntity
    {
        RejectQueryRow(entity);
        // SystemId is an alternate key in the EF model (table extensions hang off it): two new rows with
        // Guid.Empty would collide in the change tracker before reaching the interceptor, so it is set now.
        if (entity.SystemId == Guid.Empty) entity.SystemId = Guid.CreateVersion7();
        // With a number series, the number is taken on add, not on save (two new rows with an empty key
        // would collide in the change tracker).
        if (context.Numbering is { } numbering && context.Metadata.FindTable(entity.GetType()) is { } table && table.BusinessKey.Any(f => f.NumberSeries is not null))
            numbering.Assign(context, entity, table);
        context.Add(entity);
    }

    public void Remove<TEntity>(TEntity entity) where TEntity : TableEntity
    {
        RejectQueryRow(entity);
        context.Remove(entity);
    }

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        if (CodeFrame.Current is { } frame && frame.Db == context) frame.Check();
        return context.SaveChangesAsync(cancellationToken);
    }

    public async Task<TEntity> GetAsync<TEntity>(params object?[] key) where TEntity : TableEntity
    {
        var table = TableOf<TEntity>();
        return await FindAsync<TEntity>(key) ?? throw new PlatformException(
            T("The {0} does not exist. Identification fields and values: {1}", table.Caption, string.Join(", ", table.BusinessKey.Zip(key, (field, value) => $"{field.Caption}='{value}'"))));
    }

    public async Task<TEntity?> FindAsync<TEntity>(params object?[] key) where TEntity : TableEntity
    {
        var table = TableOf<TEntity>();
        var fields = table.BusinessKey.ToList();
        if (key.Length != fields.Count)
            throw new ArgumentException($"The key of {table.Caption} has {fields.Count} field(s) ({string.Join(", ", fields.Select(f => f.Caption))}) and {key.Length} value(s) were given.", nameof(key));
        // First whatever the unit of work already tracks (including added, unwritten rows: a hook running during the
        // save does not see that save's rows in the database, but it does here).
        var values = fields.Select((field, i) => Normalize(key[i], field.ClrType, field.Enum)).ToArray();
        var local = context.ChangeTracker.Entries<TEntity>()
            .Where(e => e.State != EntityState.Deleted)
            .Select(e => e.Entity)
            .FirstOrDefault(e => (!table.DataPerCompany || context.CurrentCompany is null || e.CompanyName.Length == 0 || e.CompanyName == context.CurrentCompany)
                && fields.Select((field, i) => Equals(field.GetValue(e), values[i])).All(match => match));
        var locked = IsLocked(typeof(TEntity));
        if (local is not null && !locked) return local;
        var filters = fields.Select((field, i) => new ListFilter(field.Key, ListOperator.Equals, key[i]));
        var query = (IQueryable<TEntity>)TableQuery.Where(Query<TEntity>(), table, filters, DateTimeOffset.UtcNow);
        var row = await query.FirstOrDefaultAsync();
        if (local is not null)
        {
            // With the table locked, the tracked copy is re-read with the row now locked (if it has no changes: pending ones
            // were already written by the query), so nobody works on a value another session changed before the lock.
            if (row is not null && context.Entry(local).State == EntityState.Unchanged) await context.Entry(local).ReloadAsync();
            return local;
        }
        if (row is not null) await LoadExtensionsAsync(row);
        return row;
    }

    public async Task LoadExtensionsAsync(TableEntity entity, CancellationToken cancellationToken = default)
    {
        var table = context.Metadata.FindTable(entity.GetType());
        if (table is null || entity.SystemId == Guid.Empty) return;
        var attached = entity.AttachedExtensions.Select(e => e.GetType()).ToHashSet();
        foreach (var extension in table.Extensions.Where(e => !attached.Contains(e.ClrType)))
        {
            var id = entity.SystemId;
            var row = await context.Query(extension).FirstOrDefaultAsync(x => x.SystemId == id, cancellationToken);
            if (row is TableExtension companion)
            {
                companion.IsPersisted = true;
                entity.AttachExtension(companion);
            }
        }
    }

    public async Task<TEntity?> OriginalAsync<TEntity>(TEntity entity, CancellationToken cancellationToken = default) where TEntity : TableEntity
    {
        // During a save (and in its "after" events, when EF has already accepted the changes) the snapshot the interceptor
        // took at the start applies; otherwise what EF knows about the tracked row, and for a detached row, the database value.
        if (context.Originals.TryGetValue(entity, out var snapshot))
            return (TEntity)snapshot.ToObject();
        var entry = context.Entry(entity);
        switch (entry.State)
        {
            case EntityState.Added:
                return null;
            case EntityState.Detached:
                var stored = await entry.GetDatabaseValuesAsync(cancellationToken);
                entry.State = EntityState.Detached;
                return stored is null ? null : (TEntity)stored.ToObject();
            default:
                return (TEntity)entry.OriginalValues.ToObject();
        }
    }

    /// <summary>The key value converted to the field type (a string for an enum, an int for a long…).</summary>
    private static object? Normalize(object? value, Type type, DotFoundry.Metadata.EnumMetadata? values)
    {
        if (value is null) return null;
        var target = Nullable.GetUnderlyingType(type) ?? type;
        if (target.IsInstanceOfType(value)) return value;
        if (target.IsEnum) return value is string text ? Enum.Parse(target, text, ignoreCase: true) : Enum.ToObject(target, value);
        if (values is { IsExtensible: true })
            return value is string name ? values.Parse(name) ?? throw new ArgumentException($"'{name}' is not a value of {target.Name}.") : values.FromOrdinal(Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture));
        if (target == typeof(Guid) && value is string guid) return Guid.Parse(guid);
        return Convert.ChangeType(value, target, System.Globalization.CultureInfo.InvariantCulture);
    }

    public async Task<TSetup> SetupAsync<TSetup>() where TSetup : SetupTable, new()
    {
        var setup = await FindAsync<TSetup>(string.Empty);
        if (setup is not null) return setup;
        setup = new TSetup();
        Add(setup);
        return setup;
    }

    private Metadata.TableMetadata TableOf<TEntity>() => context.Metadata.FindTable(typeof(TEntity))
        ?? throw new PlatformException($"'{typeof(TEntity).Name}' is not a table of an installed extension.");
}
