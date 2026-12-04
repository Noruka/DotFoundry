using Microsoft.EntityFrameworkCore.Storage;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Data;

/// <summary>Una fila que se va a guardar o se acaba de guardar, con lo que le pasa; lo que reciben los suscriptores de eventos de tabla.</summary>
public sealed record EntityChange(TableEntity Entity, EntityState State);

/// <summary>
/// Quien publica los eventos de tabla (<c>OnBeforeInsert</c>, <c>OnAfterModify</c>…) a los suscriptores de las extensiones.
/// Lo implementa el runtime; sin él (pruebas de datos) no hay eventos.
/// </summary>
public interface IEntityEventDispatcher
{
    /// <summary>Antes de escribir, con los ganchos de las entidades ya ejecutados; un suscriptor puede cambiar las filas.</summary>
    Task BeforeSaveAsync(PlatformDbContext context, IReadOnlyList<EntityChange> changes, CancellationToken cancellationToken);

    /// <summary>Después de escribir, dentro de la misma transacción.</summary>
    Task AfterSaveAsync(PlatformDbContext context, IReadOnlyList<EntityChange> changes, CancellationToken cancellationToken);

    /// <summary>Los eventos <c>OnBeforeRename</c> (<paramref name="before"/>) y <c>OnAfterRename</c> de una fila que se renombra.</summary>
    Task RenameAsync(PlatformDbContext context, TableEntity entity, bool before, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Los suscriptores «después» de un guardado se realimentan sin fin (<c>DF0380</c>); la transacción se revierte.</summary>
public sealed class SaveCascadeException(string message) : PlatformException(message);

/// <summary>
/// Antes de guardar, recorre el <c>ChangeTracker</c>: rellena los campos de sistema y llama a <c>OnInsert</c>,
/// <c>OnModify</c> y <c>OnDelete</c> de cada <see cref="TableEntity"/>. Una excepción de un gancho aborta el guardado.
/// En las tablas por empresa, una fila nueva sin empresa se asigna a la empresa actual del contexto; sin empresa en la
/// sesión (un job, el centro de administración) la fila debe traerla puesta. Las filas de extensión de tabla que acompañan a
/// una fila (<see cref="TableEntity.AttachedExtensions"/>) se guardan con ella. Después, publica los eventos de tabla a los
/// suscriptores (antes y después de escribir), que corren dentro de la misma transacción.
/// </summary>
public sealed class EntityHooksInterceptor(ICurrentUser currentUser, TimeProvider time, IEntityEventDispatcher? events = null) : SaveChangesInterceptor
{
    // Lo que se guardó en cada contexto, para los eventos «después»; la tabla débil no retiene contextos.
    private readonly ConditionalWeakTable<DbContext, List<EntityChange>> _pending = [];

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        BeforeAsync(eventData.Context!, CancellationToken.None).GetAwaiter().GetResult();
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await BeforeAsync(eventData.Context!, cancellationToken);
        return result;
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        ChangeLogSavedAsync(eventData.Context!, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        AfterAsync(eventData.Context!, CancellationToken.None).GetAwaiter().GetResult();
        return result;
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        await ChangeLogSavedAsync(eventData.Context!, cancellationToken);
        await AfterAsync(eventData.Context!, cancellationToken);
        return result;
    }

    /// <summary>
    /// Lo del registro de cambios de este guardado ya está escrito: espera al commit de la transacción en curso
    /// (<see cref="ChangeLogTransactionInterceptor"/>) o, sin transacción abierta (EF usó la suya y ya confirmó), va a la cola.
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
        // Mientras corren ganchos y suscriptores, sus consultas no vuelven a guardar lo pendiente (PendingChangesQueryProvider).
        using var _ = Saving(context);
        var changes = await ApplyAsync(context, cancellationToken);
        if (events is not null && changes.Count > 0)
            await events.BeforeSaveAsync((PlatformDbContext)context, changes, cancellationToken);
        // Después de ganchos y suscriptores, que también escriben valores: lo que llega a PostgreSQL cumple las reglas del campo.
        ApplyFieldRules(context);
        // Las relaciones sin clave foránea (condicionales) y los Filter de las relaciones, con los valores finales (03/12/2026).
        if (context is PlatformDbContext checkedContext)
            await RelationChecks.BeforeSaveAsync(checkedContext, cancellationToken);
        // El registro de cambios compara en memoria los valores finales con los originales; se escribe tras el commit (20/11/2026).
        if (context is PlatformDbContext { ChangeLog: { } sink } platform && sink.IsAvailable(platform.Metadata))
            ChangeLogCapture.Capture(platform, currentUser, time.GetUtcNow());
    }

    /// <summary>
    /// Las propiedades de campo de la tabla (<c>[MaxLength]</c>, <c>[NotBlank]</c>, <c>[MinValue]</c>/<c>[MaxValue]</c>,
    /// <c>[DecimalPlaces]</c>; 12/11/2026) en todo guardado, también desde el código de una extensión: una fila nueva en
    /// todos sus campos y una modificada solo en los que cambian (una fila antigua que no cumple una regla añadida después
    /// se sigue pudiendo editar en lo demás). Redondea los decimales y lanza <see cref="FieldValidationException"/> con el campo.
    /// </summary>
    private static void ApplyFieldRules(DbContext context)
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
                var value = FieldRules.Apply(field, property.CurrentValue);
                if (!Equals(value, property.CurrentValue)) property.CurrentValue = value;
            }
        }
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
        // El valor anterior de este guardado ya no hace falta; el siguiente guardado toma su propia foto.
        ((PlatformDbContext)context).Originals.Clear();
        // Lo que un suscriptor «después» haya cambiado se escribe también (y publica sus propios eventos); termina cuando ya
        // no hay cambios o, si los suscriptores se realimentan sin fin, al llegar a MaxCascade vueltas con DF0380 (03/12/2026).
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
    }

    /// <summary>Guardados encadenados como máximo por lo que cambian los suscriptores «después» de un mismo guardado.</summary>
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

        // Primero las filas de extensión de tabla que acompañan a las filas rastreadas: necesitan la SystemId de su fila. También
        // las de una fila sin cambios propios (el código solo tocó campos de la extensión): una compañera que aún no existe se
        // inserta y una que existe pero no está rastreada se escribe entera; la que ya rastrea el contexto sigue su propio estado.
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
                // Una compañera suelta se escribe entera; sus valores originales son los de la base, para el valor anterior.
                if (extension.IsPersisted && platform is not null && await companion.GetDatabaseValuesAsync(cancellationToken) is { } stored)
                    companion.OriginalValues.SetValues(stored);
            }
        }

        // La foto de lo guardado antes de los ganchos (que pueden cambiar la fila): el valor anterior de OriginalAsync.
        if (platform is not null)
            foreach (var entry in context.ChangeTracker.Entries<TableEntity>().Where(e => e.State is EntityState.Modified or EntityState.Deleted))
                platform.Originals.AddOrUpdate(entry.Entity, entry.OriginalValues.Clone());

        var changes = new List<EntityChange>();
        // Los ganchos pueden tocar otras entidades, así que se toma una foto antes de recorrer.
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

        // Los adjuntos de las filas borradas se borran con ellas, en la misma transacción.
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
    /// Renombra una fila guardada (03/12/2026): pone la clave nueva, corre <c>OnBeforeRename</c>, <see cref="TableEntity.OnRenameAsync"/>,
    /// cambia la clave en la base (las claves foráneas la arrastran con <c>ON UPDATE CASCADE</c> y las relaciones condicionales
    /// se actualizan aquí, en su empresa) y corre <c>OnAfterRename</c>, todo en la transacción del contexto (una propia si no
    /// hay). No pasa por <c>OnModify</c>. Lo pendiente del contexto se guarda antes.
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
        // Lo pendiente (también los cambios de la propia fila) se escribe antes: el renombrado solo cambia la clave.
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
        // La fila sale del rastreo mientras cambia su clave (EF Core no deja cambiar la clave de una fila rastreada).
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
                // Los ganchos pueden haber ajustado la clave nueva; la que vale es la que tiene la fila ahora.
                for (var i = 0; i < keys.Count; i++)
                    if (keys[i].GetValue(entity) is null or "")
                        throw new FieldValidationException(keys[i].Key, T("{0} must have a value.", keys[i].Caption));
                version = await UpdateKeyAsync(context, table, entity, keys, version, cancellationToken);
                renamed = true;
                await UpdateConditionalReferencesAsync(context, table, entity, keys, oldKey, cancellationToken);
            }
            // De vuelta al rastreo con la clave y la versión nuevas, como si se acabara de leer.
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
                // La fila vuelve a su clave y a su versión: nada cambió en la base (o se deshizo).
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

    /// <summary>La fila vuelve al rastreo sin cambios, con su versión (la propiedad oculta se pierde al soltarla).</summary>
    private static void Reattach(PlatformDbContext context, TableEntity entity, uint version)
    {
        var entry = context.Entry(entity);
        entry.State = EntityState.Unchanged;
        entry.Property<uint>(Version).CurrentValue = version;
        entry.State = EntityState.Unchanged;
    }

    /// <summary>Si ya hay otra fila con esa clave (en la empresa de la fila, en una tabla por empresa).</summary>
    private static async Task<bool> KeyExistsAsync(PlatformDbContext context, TableMetadata table, TableEntity entity, List<FieldMetadata> keys, object?[] values, CancellationToken cancellationToken)
    {
        var filters = keys.Select((k, i) => new Querying.ListFilter(k.Property.Name, Querying.ListOperator.Equals, values[i])).ToList();
        if (table.DataPerCompany) filters.Add(new Querying.ListFilter(nameof(TableEntity.CompanyName), Querying.ListOperator.Equals, entity.CompanyName));
        var query = (IQueryable<TableEntity>)Querying.TableQuery.Where(context.Query(table), table, filters, DateTimeOffset.UtcNow);
        return await query.AnyAsync(cancellationToken);
    }

    /// <summary>
    /// <c>UPDATE … SET clave = nueva WHERE system_id = … AND xmin = versión RETURNING xmin</c>: la versión comprueba que nadie
    /// cambió la fila desde que se leyó. Devuelve la versión nueva.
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
    /// Las relaciones condicionales que apuntan a la fila (sin clave foránea que las arrastre): las filas cuyo campo tenía la
    /// clave anterior y cuyo <c>When</c> elige esta tabla pasan a la nueva, en la empresa de la fila.
    /// </summary>
    private static async Task UpdateConditionalReferencesAsync(PlatformDbContext context, TableMetadata table, TableEntity entity, List<FieldMetadata> keys, object?[] oldKey, CancellationToken cancellationToken)
    {
        foreach (var reference in table.ConditionalReferences)
        {
            var index = keys.IndexOf(reference.Relation.Field);
            if (index < 0 || Equals(oldKey[index], keys[index].GetValue(entity)) || oldKey[index] is null) continue;
            // Con la clave anterior: la fila ya tiene la nueva, así que se busca con una copia que conserva la empresa.
            if (RelationChecks.Referencing(context, reference, oldKey[index]!, entity) is not { } referencing) continue;
            await (Task<int>)SetMethod.MakeGenericMethod(reference.Source.ClrType, reference.Field.ClrType)
                .Invoke(null, [referencing, reference.Field.Property.Name, keys[index].GetValue(entity), cancellationToken])!;
        }
    }

    private static readonly System.Reflection.MethodInfo SetMethod = typeof(EntityHooksInterceptor).GetMethod(nameof(SetAsync), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

    private static Task<int> SetAsync<TEntity, TValue>(IQueryable<TableEntity> query, string property, object? value, CancellationToken cancellationToken) where TEntity : TableEntity
        => ((IQueryable<TEntity>)query).ExecuteUpdateAsync(s => s.SetProperty(e => EF.Property<TValue>(e, property), (TValue)value!), cancellationToken);

    /// <summary>Un gancho de tabla corre con los permisos de quien actúa más los indirectos que declara la tabla (03/12/2026).</summary>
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
