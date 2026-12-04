using Microsoft.EntityFrameworkCore;
using Npgsql;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime.Security;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime;

/// <summary>Una fila leída para editarla: la entidad y la versión (<c>xmin</c>) con la que se comprobará la concurrencia al guardar.</summary>
public sealed record TableRecord(TableEntity Entity, uint Version)
{
    /// <summary>Los campos computed de memoria que fallaron al leer la fila: se quedan vacíos y la UI lo avisa.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>Una página de una lista: las filas pedidas y, si se pidió, cuántas hay en total con esos filtros.</summary>
public sealed record TablePage(IReadOnlyList<TableEntity> Items, int Total)
{
    /// <summary>Los campos computed de memoria que fallaron en el tramo: se quedan vacíos y la UI lo avisa.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>
/// Operaciones genéricas sobre una tabla conocida por sus metadatos, las que necesita el cliente genérico (lista y ficha)
/// y mañana OData: leer una página con filtros y orden, buscar una fila, guardarla con control de concurrencia y borrar
/// una selección. Cada escritura es una acción de usuario y va en su propio <see cref="UnitOfWorkScope"/>, así que los
/// ganchos de la entidad (<c>OnInsert</c>, <c>OnModify</c>, <c>OnDelete</c>) corren dentro de la transacción.
/// Cada operación comprueba antes el permiso de tabla de quien actúa (<see cref="IPermissions"/>: leer, insertar,
/// modificar o borrar); sin seguridad registrada (pruebas) se permite todo.
/// Una tabla virtual (<see cref="TableType.Virtual"/>) lee y escribe por su <see cref="TableSource{TEntity}"/> y se filtra,
/// ordena y pagina en memoria; en una tabla normal con origen, las escrituras que este sobrescribe sustituyen a EF Core
/// (15/10/2026, ver <see cref="TableSources"/>).
/// </summary>
public sealed class TableService(IDbContextFactory<PlatformDbContext> factory, TimeProvider time, IPermissions? permissions = null, DotFoundry.Extensions.ICurrentUser? user = null, TableSources? sources = null,
    Extensibility.ComputedFieldsRunner? computed = null)
{
    private readonly Extensibility.ComputedFieldsRunner _computed = computed ?? new(factory, user ?? new DevelopmentUser(), time);

    /// <summary>El usuario de <c>%me</c> en los filtros de lo que se consulta (<see cref="FilterExpression.ForUser"/>).</summary>
    private IDisposable Me() => FilterExpression.ForUser(user?.UserCode);

    private const string Version = "xmin";
    private readonly IPermissions _permissions = permissions ?? AllowAllPermissions.Instance;

    // La transacción en curso de InTransactionAsync: las lecturas y escrituras de dentro la comparten.
    private static readonly AsyncLocal<UnitOfWorkScope?> Transaction = new();

    /// <summary>
    /// El contexto de la transacción de <see cref="InTransactionAsync{T}"/> en curso, o null. La validación de campos
    /// (<c>EventDispatcher.ValidateAsync</c>) lo usa para ver lo que se acaba de escribir en ella.
    /// </summary>
    public static PlatformDbContext? CurrentTransaction => Transaction.Value?.Context;

    /// <summary>
    /// Ejecuta varias operaciones como una sola acción de usuario: todo lo que este servicio lee y escribe dentro comparte
    /// una unidad de trabajo, cada guardado se escribe al momento (con sus ganchos, numeración y claves) y el conjunto se
    /// confirma al terminar o se revierte entero si algo lanza. Es la inserción profunda de la API (un documento con sus
    /// líneas). Dentro de otra, se une a ella.
    /// </summary>
    public async Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken = default)
    {
        if (Transaction.Value is not null)
            return await work();
        await using var scope = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
        // Confirmar a mitad dejaría medio documento: la transacción es de quien la abrió (03/12/2026).
        scope.Context.CommitDenied = DotFoundry.Globalization.Translations.T("You cannot commit inside a request that saves several records together.");
        Transaction.Value = scope;
        try
        {
            var result = await work();
            await scope.CompleteAsync(cancellationToken);
            return result;
        }
        finally
        {
            Transaction.Value = null;
        }
    }

    /// <summary>Un contexto para leer: el de la transacción en curso (sin cerrarlo) o uno nuevo.</summary>
    private async Task<ContextLease> ReadContextAsync(bool tracking, CancellationToken cancellationToken)
    {
        if (Transaction.Value is { } scope)
            return new ContextLease(scope.Context, owned: false, tracking);
        return new ContextLease(await factory.CreateDbContextAsync(cancellationToken), owned: true, tracking);
    }

    private readonly struct ContextLease : IAsyncDisposable
    {
        private readonly bool _owned;
        private readonly QueryTrackingBehavior _previous;

        public ContextLease(PlatformDbContext context, bool owned, bool tracking)
        {
            Context = context;
            _owned = owned;
            _previous = context.ChangeTracker.QueryTrackingBehavior;
            if (!tracking) context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        }

        public PlatformDbContext Context { get; }

        public ValueTask DisposeAsync()
        {
            if (_owned) return Context.DisposeAsync();
            Context.ChangeTracker.QueryTrackingBehavior = _previous;
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>Las filas de un tramo con sus filtros y orden; <paramref name="count"/> pide además el total (una consulta más).</summary>
    public async Task<TablePage> ListAsync(TableMetadata table, ListQuery query, bool count = true, CancellationToken cancellationToken = default)
    {
        using var me = Me();
        _permissions.Require(table.ClrType, TablePermission.Read);
        if (table.IsVirtual)
        {
            var rows = await VirtualRowsAsync(table, query.Filters, cancellationToken);
            var page = TableQuery.Apply(rows, table, query, time.GetUtcNow());
            var all = count ? Queryable.Count(TableQuery.Restrict(TableQuery.Search(TableQuery.Where(rows, table, query.Filters, time.GetUtcNow()), table, query), table, query).Cast<TableEntity>()) : -1;
            List<TableEntity> found = [.. page.Cast<TableEntity>()];
            return new TablePage(found, all) { Warnings = await _computed.ApplyAsync(table, found, cancellationToken: cancellationToken) };
        }
        RequireFlowSources(table, query);
        await using var lease = await ReadContextAsync(tracking: false, cancellationToken);
        var context = lease.Context;
        var now = time.GetUtcNow();
        var scope = FlowScope.From(table, query.Filters, now);
        var source = context.Query(table, scope);
        var items = await FlowFields.LoadAsync(TableQuery.Apply(source, table, query, now, context.Query), table, context.Query, CanCalculate, CanRead, scope, cancellationToken);
        var total = count ? await TableQuery.CountAsync(TableQuery.Restrict(TableQuery.Search(TableQuery.Where(source, table, query.Filters, now, context.Query), table, query, context.Query), table, query, context.Query), cancellationToken) : -1;
        return new TablePage(items, total) { Warnings = await _computed.ApplyAsync(table, items, cancellationToken: cancellationToken) };
    }

    /// <summary>
    /// Los totales de la barra bajo una lista, en el orden de <paramref name="totals"/>, sobre las filas que cumplen los filtros
    /// y la búsqueda de <paramref name="query"/> (sin su orden ni su tramo); con <paramref name="selection"/>, solo esas filas.
    /// Un calculado que quien actúa no puede calcular (<see cref="CanCalculate"/>) da null, como su columna.
    /// </summary>
    public async Task<IReadOnlyList<decimal?>> TotalsAsync(TableMetadata table, ListQuery query, IReadOnlyList<(FieldMetadata Field, TotalKind Kind)> totals,
        IReadOnlyCollection<Guid>? selection = null, CancellationToken cancellationToken = default)
    {
        using var me = Me();
        _permissions.Require(table.ClrType, TablePermission.Read);
        if (totals.Count == 0)
            return [];
        var filters = selection is null ? query.Filters : [.. query.Filters, BySystemId(table, selection)];
        var now = time.GetUtcNow();
        var scope = FlowScope.From(table, filters, now);
        var results = new decimal?[totals.Count];
        if (table.IsVirtual)
        {
            var rows = TableQuery.Restrict(TableQuery.Search(TableQuery.Where(await VirtualRowsAsync(table, filters, cancellationToken), table, filters, now), table, query), table, query);
            for (var i = 0; i < totals.Count; i++)
                results[i] = await TableAggregates.TotalAsync(rows, table, totals[i].Field, totals[i].Kind, null, scope, cancellationToken);
            return results;
        }
        RequireFlowSources(table, query);
        await using var lease = await ReadContextAsync(tracking: false, cancellationToken);
        var context = lease.Context;
        var source = TableQuery.Restrict(TableQuery.Search(TableQuery.Where(context.Query(table, scope), table, filters, now, context.Query), table, query, context.Query), table, query, context.Query);
        for (var i = 0; i < totals.Count; i++)
        {
            var (field, kind) = totals[i];
            if (!CanCalculate(field))
                continue;
            results[i] = await TableAggregates.TotalAsync(source, table, field, kind, context.Query, scope, cancellationToken);
        }
        return results;
    }

    /// <summary>Cuántas filas cumplen los filtros (para «seleccionar todas las que coinciden»).</summary>
    public async Task<int> CountAsync(TableMetadata table, IReadOnlyList<ListFilter> filters, CancellationToken cancellationToken = default)
    {
        using var me = Me();
        _permissions.Require(table.ClrType, TablePermission.Read);
        if (table.IsVirtual)
            return Queryable.Count(TableQuery.Where(await VirtualRowsAsync(table, filters, cancellationToken), table, filters, time.GetUtcNow()).Cast<TableEntity>());
        RequireFlowSources(table, new ListQuery { Filters = filters });
        await using var lease = await ReadContextAsync(tracking: false, cancellationToken);
        var context = lease.Context;
        var now = time.GetUtcNow();
        return await TableQuery.CountAsync(TableQuery.Where(context.Query(table, FlowScope.From(table, filters, now)), table, filters, now, context.Query), cancellationToken);
    }

    /// <summary>La fila con ese <c>SystemId</c>, o null si no existe.</summary>
    public async Task<TableRecord?> FindAsync(TableMetadata table, Guid systemId, CancellationToken cancellationToken = default)
    {
        _permissions.Require(table.ClrType, TablePermission.Read);
        if (table.IsVirtual)
        {
            var filters = new[] { BySystemId(table, [systemId]) };
            var found = TableQuery.Where(await VirtualRowsAsync(table, filters, cancellationToken), table, filters, time.GetUtcNow()).Cast<TableEntity>().FirstOrDefault();
            return found is null ? null : new TableRecord(found, VirtualVersion) { Warnings = await _computed.ApplyAsync(table, [found], cancellationToken: cancellationToken) };
        }
        await using var lease = await ReadContextAsync(tracking: true, cancellationToken);
        var context = lease.Context;
        var rows = await FlowFields.LoadAsync(TableQuery.Where(context.Query(table), table, [BySystemId(table, [systemId])], time.GetUtcNow()), table, context.Query, CanCalculate, CanRead, new FlowScope(time.GetUtcNow()), cancellationToken);
        if (rows.Count == 0)
            return null;
        // La fila de una consulta no se rastrea ni tiene versión: es de solo lectura.
        if (table.IsQuery)
            return new TableRecord(rows[0], VirtualVersion);
        return new TableRecord(rows[0], context.Entry(rows[0]).Property<uint>(Version).CurrentValue) { Warnings = await _computed.ApplyAsync(table, rows, cancellationToken: cancellationToken) };
    }

    /// <summary>
    /// ¿Puede quien actúa leer la tabla origen del campo calculado? Sin ese permiso el campo se queda sin calcular
    /// (calcularlo exige leer la tabla de la que sale el dato).
    /// </summary>
    public bool CanCalculate(FieldMetadata field)
        => field.CalculationSources().All(source => _permissions.Can(source.ClrType, TablePermission.Read)) && (!field.IsExtensionField || CanRead(field.Owner));

    /// <summary>¿Puede quien actúa leer la tabla compañera de una extensión de tabla? Sin ese permiso, sus campos se quedan vacíos.</summary>
    public bool CanRead(TableMetadata table) => _permissions.Can(table.ClrType, TablePermission.Read);

    /// <summary>
    /// ¿Puede quien actúa hacer eso en la tabla? Sus permisos de tabla y, si la tabla tiene origen
    /// (<see cref="TableSource{TEntity}"/>), que el origen le dé acceso y haga esa operación. Es lo que decide si la UI pinta
    /// «New», «Delete», «Edit list» o la ficha editable, y si una página sale en el buscador.
    /// </summary>
    public bool Can(TableMetadata table, TablePermission permission)
    {
        // Una consulta solo se lee (03/12/2026).
        if (table.IsQuery)
            return permission == TablePermission.Read && _permissions.Can(table.ClrType, TablePermission.Read);
        if (!_permissions.Can(table.ClrType, permission))
            return false;
        if (sources?.Find(table) is not { } source)
            return !table.IsVirtual || sources is null;
        if (!source.Access)
            return false;
        var needed = (permission.HasFlag(TablePermission.Read) ? TableOperations.Read : 0)
            | (permission.HasFlag(TablePermission.Insert) ? TableOperations.Insert : 0)
            | (permission.HasFlag(TablePermission.Modify) ? TableOperations.Modify : 0)
            | (permission.HasFlag(TablePermission.Delete) ? TableOperations.Delete : 0);
        return (source.Operations & needed) == needed;
    }

    /// <summary>
    /// ¿Puede quien actúa abrir la página? Que pueda ejecutarla y, si su tabla tiene origen, que el origen le dé acceso (las
    /// pantallas de la plataforma, solo para administradores); el estado de un asistente vive en memoria y no tiene origen. Es lo que filtra el buscador y lo que comprueba la página al abrirse.
    /// </summary>
    public bool CanOpen(PageMetadata page)
        => _permissions.CanRun(page.ClrType) && (page.Kind == PageKind.Wizard || (sources?.Find(page.Table) is not { } source ? !page.Table.IsVirtual || sources is null : source.Access));

    /// <summary>La fila de una consulta no se inserta, cambia, renombra ni borra (<c>DF0277</c>).</summary>
    private static void RejectQuery(TableMetadata table)
    {
        if (table.IsQuery)
            throw new PlatformException(DotFoundry.Globalization.Translations.T("{0} is a query; a query is read-only.", table.Caption) + " (DF0277)");
    }

    /// <summary>Versión de una fila virtual: los orígenes no llevan control de concurrencia, el último que guarda gana.</summary>
    public const uint VirtualVersion = 0;

    /// <summary>Las filas del origen de una tabla virtual, como consulta en memoria con el tipo de la tabla.</summary>
    private async Task<IQueryable> VirtualRowsAsync(TableMetadata table, IReadOnlyList<ListFilter> filters, CancellationToken cancellationToken)
    {
        var rows = await RequireSources().ReadAsync(table, filters, cancellationToken);
        return TableSources.AsQueryable(table, rows);
    }

    private TableSources RequireSources() => sources
        ?? throw new InvalidOperationException("Virtual tables need the TableSources service (AddDotFoundryPlatform registers it).");

    /// <summary>¿Puede quien actúa leer la tabla a la que apunta la relación del campo (para el desplegable de la ficha)?</summary>
    public bool CanLookup(FieldMetadata field)
        => field.Relation is null || _permissions.Can(field.Relation.Table.ClrType, TablePermission.Read);

    /// <summary>Como <see cref="CanLookup(FieldMetadata)"/> con la relación que vale para esa fila (las condicionales dependen de ella).</summary>
    public bool CanLookup(FieldMetadata field, TableEntity? row)
        => RelationChecks.RelationFor(field, row is null ? null : EntityTools.Owner(row, field)) is not { } relation || _permissions.Can(relation.Table.ClrType, TablePermission.Read);

    /// <summary>
    /// Renombra una fila (03/12/2026): cambia su clave a <paramref name="newKey"/> (los valores de los campos <c>[Key]</c>, sin
    /// la empresa) comprobando que nadie la cambió desde <paramref name="version"/>; las filas que la referencian cambian con
    /// ella. Pasa por <c>OnRename</c> y los eventos de renombrar, no por <c>OnModify</c>. Devuelve la fila con su nueva versión.
    /// </summary>
    public async Task<TableRecord> RenameAsync(TableMetadata table, Guid systemId, uint version, IReadOnlyList<object?> newKey, CancellationToken cancellationToken = default)
    {
        RejectQuery(table);
        _permissions.Require(table.ClrType, TablePermission.Modify);
        if (!table.AllowRename || sources?.Find(table) is not null)
            throw new PlatformException(T("{0} cannot be renamed.", table.Caption));
        var shared = Transaction.Value;
        await using var own = shared is null ? await UnitOfWorkScope.BeginAsync(factory, cancellationToken) : null;
        var scope = shared ?? own!;
        var entity = await ((IQueryable<TableEntity>)TableQuery.Where(scope.Context.Query(table), table, [BySystemId(table, [systemId])], time.GetUtcNow())).FirstOrDefaultAsync(cancellationToken)
            ?? throw new PlatformException(T("The row no longer exists. It may have been deleted by someone else."));
        if (scope.Context.Entry(entity).Property<uint>(Version).CurrentValue != version)
            throw new DbUpdateConcurrencyException(T("Someone else changed or deleted the record after you opened it."));
        await scope.Context.Data.LoadExtensionsAsync(entity, cancellationToken);
        using var frame = DotFoundry.Data.CodeFrame.Enter(scope.Context, _permissions is AllowAllPermissions ? null : _permissions);
        try
        {
            await scope.Context.Data.RenameAsync(entity, [.. newKey]);
            if (own is not null) await own.CompleteAsync(cancellationToken);
        }
        catch (Exception ex) when (UserErrors.Locked(ex, table) is { } locked)
        {
            throw locked;
        }
        if (own is null)
            return new TableRecord(entity, scope.Context.Entry(entity).Property<uint>(Version).CurrentValue);
        return await FindAsync(table, systemId, cancellationToken) ?? throw new PlatformException(T("The row no longer exists. It may have been deleted by someone else."));
    }

    /// <summary>Ordenar o filtrar por un campo calculado cuya tabla origen no se puede leer revelaría el dato: se rechaza.</summary>
    private void RequireFlowSources(TableMetadata table, ListQuery query)
    {
        // El buscador lleva sus campos en ValueEnd: se comprueban como los filtros.
        var searched = query.Filters.Where(f => f.IsSearch).SelectMany(f => (f.ValueEnd?.ToString() ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries));
        foreach (var name in query.Filters.Select(f => f.Property).Concat(searched).Concat(query.Sort.Select(s => s.Property)))
        {
            var field = table.FindField(name);
            foreach (var source in field?.CalculationSources() ?? [])
                _permissions.Require(source.ClrType, TablePermission.Read);
            if (field is { IsExtensionField: true })
                _permissions.Require(field.Owner.ClrType, TablePermission.Read);
        }
    }

    /// <summary>
    /// La fila de la tabla relacionada a la que apunta el valor de un campo con relación, o null si no existe
    /// (el desplegable de la ficha la muestra; comprobar el valor al guardar lo hace la clave foránea).
    /// </summary>
    public Task<TableEntity?> FindRelatedAsync(FieldMetadata field, object? value, CancellationToken cancellationToken = default)
        => FindRelatedAsync(field, value, null, cancellationToken);

    /// <summary>Como <see cref="FindRelatedAsync(FieldMetadata, object?, CancellationToken)"/> con la relación que vale para la fila <paramref name="row"/>.</summary>
    public async Task<TableEntity?> FindRelatedAsync(FieldMetadata field, object? value, TableEntity? row, CancellationToken cancellationToken = default)
    {
        var relation = RelationChecks.RelationFor(field, row is null ? null : EntityTools.Owner(row, field));
        if (relation is null && field.Relations.Count > 0) return null;
        if (relation is null) throw new ArgumentException($"'{field.Property.Name}' has no relation.", nameof(field));
        if (value is null or "") return null;
        var page = await ListAsync(relation.Table, new ListQuery { Filters = [new ListFilter(relation.Field.Key, ListOperator.Equals, value)], Take = 1 }, count: false, cancellationToken);
        return page.Items.Count == 0 ? null : page.Items[0];
    }

    /// <summary>
    /// Guarda desde una página: como <see cref="SaveAsync(TableMetadata, TableEntity, uint?, CancellationToken)"/>, pero antes
    /// comprueba sobre la fila guardada las reglas <c>Editable</c> de la página y de sus campos, para que un cambio que la
    /// pantalla no permite tampoco entre por otro camino (un borrador forzado en el navegador, la API).
    /// </summary>
    public async Task<TableRecord> SaveAsync(PageMetadata page, TableEntity entity, uint? version, CancellationToken cancellationToken = default)
    {
        if (version is not null && page.HasEditableRules && await FindAsync(page.Table, entity.SystemId, cancellationToken) is { } stored)
        {
            // Las condiciones por método miran el estado de la página, que viaja con la fila de la pantalla (03/12/2026).
            Pages.PageStateStore.CopyStamp(page, entity, stored.Entity);
            CheckEditable(page, stored.Entity, entity);
        }
        return await SaveAsync(page.Table, entity, version, cancellationToken);
    }

    /// <summary>Lanza si <paramref name="changed"/> cambia algo que las reglas <c>Editable</c> no permiten en <paramref name="stored"/>.</summary>
    public static void CheckEditable(PageMetadata page, TableEntity stored, TableEntity changed)
    {
        var differs = page.Table.AllFields.Where(f => f.IsStored && !f.IsSystem && !Same(f.GetValue(stored), f.GetValue(changed))).ToList();
        if (differs.Count == 0) return;
        if (page.Layout.EditableWhen is { } editable && !editable(stored))
            throw new PlatformException(page.Layout.ReadOnlyMessage is { } message ? Of(page.ClrType.Assembly, message) : T("This {0} cannot be changed.", page.Table.Caption.ToLowerInvariant()));
        foreach (var layout in page.Layout.Columns.Concat(page.Layout.Groups.SelectMany(g => g.Fields)).Where(l => l.EditableWhen is not null))
        {
            if (page.FindField(layout.Property) is { } field && differs.Contains(field) && !layout.EditableWhen!(stored))
                throw new FieldValidationException(field.Key, T("{0} cannot be changed.", layout.Caption is { } caption ? Of(page.ClrType.Assembly, caption) : field.Caption));
        }
    }

    private static bool Same(object? a, object? b) => a is byte[] x && b is byte[] y ? x.AsSpan().SequenceEqual(y) : Equals(a, b);

    /// <summary>
    /// Inserta la fila (<paramref name="version"/> null) o la actualiza comprobando que nadie la cambió desde que se leyó;
    /// si alguien lo hizo, <see cref="DbUpdateConcurrencyException"/>. Devuelve la fila con su nueva versión.
    /// </summary>
    public async Task<TableRecord> SaveAsync(TableMetadata table, TableEntity entity, uint? version, CancellationToken cancellationToken = default)
    {
        if (!table.ClrType.IsInstanceOfType(entity))
            throw new ArgumentException($"The entity is not a {table.ClrType.Name}.", nameof(entity));
        RejectQuery(table);
        _permissions.Require(table.ClrType, version is null ? TablePermission.Insert : TablePermission.Modify);
        var operation = version is null ? TableOperations.Insert : TableOperations.Modify;
        if (table.IsVirtual || sources?.Find(table) is { } overridden && overridden.Implemented.HasFlag(operation))
        {
            if (!Can(table, version is null ? TablePermission.Insert : TablePermission.Modify))
                throw new PlatformException(version is null ? T("Rows cannot be added to {0}.", table.Caption) : T("{0} cannot be changed.", table.Caption));
            if (version is null && entity.SystemId == Guid.Empty && !table.IsVirtual)
                entity.SystemId = Guid.NewGuid();
            if (version is null) entity.OnInsert(); else entity.OnModify();
            // Un origen no pasa por EntityHooksInterceptor: las propiedades de campo de la tabla se aplican aquí (12/11/2026).
            foreach (var rule in table.AllFields.Where(f => f.IsStored && !f.IsSystem && FieldRules.HasRules(f)))
                rule.SetValue(entity, FieldRules.Apply(rule, rule.GetValue(entity)));
            var fields = table.AllFields.Where(f => !f.IsVariable).ToList();
            var sent = fields.Select(f => f.GetValue(entity)).ToList();
            var saved = await RequireSources().WriteAsync(table, operation, entity, cancellationToken);
            if (table.IsVirtual)
            {
                // Quien guardó sigue editando su objeto: recibe lo que dejó el origen (su SystemId, los campos que calcula),
                // salvo en los campos que cambió mientras el origen guardaba, que se guardarán después.
                if (!ReferenceEquals(saved, entity))
                    for (var i = 0; i < fields.Count; i++)
                        if (Same(fields[i].GetValue(entity), sent[i]))
                            fields[i].SetValue(entity, fields[i].GetValue(saved));
                entity.SystemId = saved.SystemId;
                return new TableRecord(entity, VirtualVersion);
            }
            // Una tabla normal: la fila que dejó el origen, con su versión, para seguir editándola.
            return await FindAsync(table, saved.SystemId, cancellationToken) ?? throw new PlatformException(T("The row no longer exists. It may have been deleted by someone else."));
        }
        // Dentro de InTransactionAsync se escribe en su unidad de trabajo, que confirma al final; si no, en una propia.
        var shared = Transaction.Value;
        await using var own = shared is null ? await UnitOfWorkScope.BeginAsync(factory, cancellationToken) : null;
        var scope = shared ?? own!;
        var entry = scope.Context.Entry(entity);
        if (version is null)
        {
            entry.State = EntityState.Added;
        }
        else
        {
            // La fila llega suelta (de la ficha, de la lista o de la API) y se escribe entera; sus valores originales son los de
            // la base, para que los ganchos y suscriptores tengan el valor anterior (IDataContext.OriginalAsync).
            entry.State = EntityState.Modified;
            if (await entry.GetDatabaseValuesAsync(cancellationToken) is { } stored)
                entry.OriginalValues.SetValues(stored);
            entry.Property(Version).OriginalValue = version.Value;
        }
        // Los ganchos de la tabla corren con los permisos de quien actúa más los indirectos que declara la tabla (03/12/2026).
        using var frame = DotFoundry.Data.CodeFrame.Enter(scope.Context, _permissions is AllowAllPermissions ? null : _permissions);
        try
        {
            if (own is not null) await own.CompleteAsync(cancellationToken);
            else await scope.Context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } violation)
        {
            // Una clave secundaria única ([Unique], [Index(Unique = true)]), propia o de una extensión de tabla: junto a su primer campo.
            if (UniqueIndex(table, violation.ConstraintName) is { } index)
                throw UniqueViolation(index, entity);
            // La clave primaria repetida: el mensaje de PostgreSQL no dice nada útil al usuario (y oculta el detalle).
            var key = string.Join(" · ", table.BusinessKey.Select(k => k.GetValue(entity)));
            throw new PlatformException(T("{0} '{1}' already exists.", table.Caption, key));
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.StringDataRightTruncation })
        {
            // Red final (12/11/2026): un texto más largo que su columna que esquivó FieldRules (una columna más corta que su
            // [MaxLength], un valor escrito por SQL). PostgreSQL no dice qué columna: se busca el texto que no cabe.
            throw TooLong(table, entity);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } violation)
        {
            // La clave foránea de una relación: el valor no existe en la tabla relacionada. Se muestra junto al campo.
            // También las de los campos de sus extensiones de tabla (la clave foránea es de la tabla compañera).
            var field = table.AllFields.FirstOrDefault(f => f.Relation?.ConstraintName == violation.ConstraintName);
            if (field is null) throw;
            var value = field.GetValue(entity);
            throw new FieldValidationException(field.Key, value is null or "" ? T("{0} must have a value.", field.Caption) : T("'{0}' does not exist in {1}.", value, field.Relation!.Table.Caption));
        }
        catch (Exception ex) when (UserErrors.Locked(ex, table) is { } locked)
        {
            throw locked;
        }
        return new TableRecord(entity, entry.Property<uint>(Version).CurrentValue);
    }

    /// <summary>
    /// El error de PostgreSQL 22001 (texto demasiado largo) traducido: en el primer campo de texto cuyo valor supera su
    /// <c>[MaxLength]</c>, con el mensaje de la regla; si ninguno lo supera, un error legible de la tabla.
    /// </summary>
    public static PlatformException TooLong(TableMetadata table, TableEntity entity)
    {
        foreach (var field in table.AllFields.Where(f => f.IsStored && f.MaxLength is not null))
            if (field.GetValue(entity) is string text && FieldRules.Check(field, text) is { } message)
                return new FieldValidationException(field.Key, message);
        return new PlatformException(T("A text value is too long for its field in {0}.", table.Caption));
    }

    /// <summary>La clave secundaria única de la tabla o de sus extensiones con ese nombre de índice, o null.</summary>
    public static IndexMetadata? UniqueIndex(TableMetadata table, string? name)
        => name is null ? null : table.Indexes.Concat(table.Extensions.SelectMany(e => e.Indexes)).FirstOrDefault(i => i.Unique && i.Name == name);

    /// <summary>El error de una clave secundaria repetida, en su primer campo: «Ya hay un Documento con External Id 'X'».</summary>
    public static FieldValidationException UniqueViolation(IndexMetadata index, TableEntity entity)
    {
        var table = index.Fields[0].Owner.Extends ?? index.Fields[0].Owner;
        var values = string.Join(" · ", index.Fields.Select(f => f.GetValue(entity)));
        var captions = string.Join(", ", index.Fields.Select(f => f.Caption));
        return new FieldValidationException(index.Fields[0].Key, T("There is already a {0} with {1} '{2}'.", table.Caption.ToLowerInvariant(), captions, values));
    }

    /// <summary>
    /// Cuántas filas borra como mucho una operación masiva: pasan por sus ganchos en una sola transacción, así que más
    /// serían memoria y bloqueos largos; por encima se rechaza con <c>DF0384</c> (03/12/2026).
    /// </summary>
    public const int MaxBulkRows = 10_000;

    /// <summary>Borra las filas que cumplen los filtros (toda la selección, también la que no está en pantalla), pasando por <c>OnDelete</c>.</summary>
    public async Task<int> DeleteAsync(TableMetadata table, IReadOnlyList<ListFilter> filters, CancellationToken cancellationToken = default)
    {
        using var me = Me();
        RejectQuery(table);
        _permissions.Require(table.ClrType, TablePermission.Delete);
        if (table.IsVirtual || sources?.Find(table) is { } overridden && overridden.Implemented.HasFlag(TableOperations.Delete))
        {
            if (!Can(table, TablePermission.Delete))
                throw new PlatformException(T("Rows of {0} cannot be deleted.", table.Caption));
            IReadOnlyList<TableEntity> targets;
            if (table.IsVirtual)
                targets = [.. TableQuery.Where(await VirtualRowsAsync(table, filters, cancellationToken), table, filters, time.GetUtcNow()).Cast<TableEntity>()];
            else
            {
                await using var context = await factory.CreateDbContextAsync(cancellationToken);
                context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
                targets = await TableQuery.ToListAsync(TableQuery.Where(context.Query(table), table, filters, time.GetUtcNow(), context.Query), MaxBulkRows, cancellationToken);
            }
            foreach (var row in targets)
            {
                row.OnDelete();
                await RequireSources().WriteAsync(table, TableOperations.Delete, row, cancellationToken);
            }
            return targets.Count;
        }
        // Dentro de InTransactionAsync (un grupo atómico de $batch) se borra en su unidad de trabajo; si no, en una propia.
        var shared = Transaction.Value;
        await using var own = shared is null ? await UnitOfWorkScope.BeginAsync(factory, cancellationToken) : null;
        var scope = shared ?? own!;
        var rows = await TableQuery.ToListAsync(TableQuery.Where(scope.Context.Query(table), table, filters, time.GetUtcNow(), scope.Context.Query), MaxBulkRows, cancellationToken);
        scope.Context.RemoveRange(rows);
        // Los ganchos de la tabla corren con los permisos de quien actúa más los indirectos que declara la tabla (03/12/2026).
        using var frame = DotFoundry.Data.CodeFrame.Enter(scope.Context, _permissions is AllowAllPermissions ? null : _permissions);
        try
        {
            if (own is not null) await own.CompleteAsync(cancellationToken);
            else await scope.Context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation } violation)
        {
            // PostgreSQL 18 informa de una clave ON DELETE RESTRICT con 23001 (restrict_violation); hasta la 17, con 23503.
            // Una relación con OnDelete = Restrict: alguna fila de otra tabla sigue apuntando a una de las que se borran.
            var referencing = scope.Context.Metadata.Tables.SelectMany(t => t.Relations.Select(f => (Table: t, Field: f)))
                .FirstOrDefault(r => r.Field.Relation!.ConstraintName == violation.ConstraintName);
            if (referencing.Field is null) throw;
            throw new PlatformException(rows.Count == 1
                ? T("The row cannot be deleted because {0} rows still refer to it ({1}).", (referencing.Table.Extends ?? referencing.Table).Caption, referencing.Field.Caption)
                : T("A row cannot be deleted because {0} rows still refer to it ({1}).", (referencing.Table.Extends ?? referencing.Table).Caption, referencing.Field.Caption));
        }
        catch (Exception ex) when (UserErrors.Locked(ex, table) is { } locked)
        {
            throw locked;
        }
        return rows.Count;
    }

    /// <summary>Borra las filas con esos <c>SystemId</c>.</summary>
    public Task<int> DeleteAsync(TableMetadata table, IReadOnlyCollection<Guid> systemIds, CancellationToken cancellationToken = default)
        => systemIds.Count == 0 ? Task.FromResult(0) : DeleteAsync(table, [BySystemId(table, systemIds)], cancellationToken);

    /// <summary>Filtro «SystemId es uno de estos».</summary>
    public static ListFilter BySystemId(TableMetadata table, IEnumerable<Guid> systemIds)
        => TableQuery.AnyOf(table.Field(nameof(TableEntity.SystemId)), systemIds.Cast<object>());
}
