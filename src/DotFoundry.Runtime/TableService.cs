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

/// <summary>A row read for editing: the entity and the version (<c>xmin</c>) used to check concurrency on save.</summary>
public sealed record TableRecord(TableEntity Entity, uint Version)
{
    /// <summary>In-memory computed fields that failed while reading the row: they stay empty and the UI warns about it.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>A page of a list: the requested rows and, if requested, the total count matching the filters.</summary>
public sealed record TablePage(IReadOnlyList<TableEntity> Items, int Total)
{
    /// <summary>In-memory computed fields that failed in the range: they stay empty and the UI warns about it.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>
/// Generic operations on a table known by its metadata, as needed by the generic client (list and card) and the API:
/// read a page with filters and sorting, find a row, save it with concurrency control and delete a selection. Each write
/// is a user action in its own <see cref="UnitOfWorkScope"/>, so the entity hooks (<c>OnInsert</c>, <c>OnModify</c>,
/// <c>OnDelete</c>) run inside the transaction.
/// Each operation first checks the caller's table permission (<see cref="IPermissions"/>: read, insert, modify or
/// delete); without security registered (tests) everything is allowed.
/// A virtual table (<see cref="TableType.Virtual"/>) reads and writes through its <see cref="TableSource{TEntity}"/> and is
/// filtered, sorted and paged in memory; on a normal table with a source, the writes the source overrides replace EF Core
/// (see <see cref="TableSources"/>).
/// </summary>
public sealed class TableService(IDbContextFactory<PlatformDbContext> factory, TimeProvider time, IPermissions? permissions = null, DotFoundry.Extensions.ICurrentUser? user = null, TableSources? sources = null,
    Extensibility.ComputedFieldsRunner? computed = null, Debugging.DebugWatch? debug = null)
{
    private readonly Extensibility.ComputedFieldsRunner _computed = computed ?? new(factory, user ?? new DevelopmentUser(), time);

    /// <summary>The user for <c>%me</c> in query filters (<see cref="FilterExpression.ForUser"/>).</summary>
    private IDisposable Me() => FilterExpression.ForUser(user?.UserCode);

    private const string Version = "xmin";
    private readonly IPermissions _permissions = permissions ?? AllowAllPermissions.Instance;

    // The current InTransactionAsync transaction: reads and writes inside it share it.
    private static readonly AsyncLocal<UnitOfWorkScope?> Transaction = new();

    /// <summary>
    /// The context of the current <see cref="InTransactionAsync{T}"/> transaction, or null. Field validation
    /// (<c>EventDispatcher.ValidateAsync</c>) uses it to see what was just written in it.
    /// </summary>
    public static PlatformDbContext? CurrentTransaction => Transaction.Value?.Context;

    /// <summary>
    /// Runs several operations as a single user action: everything this service reads and writes inside shares one unit of
    /// work, each save is written immediately (with its hooks, numbering and keys) and the whole is committed at the end or
    /// rolled back entirely if anything throws. This is the API's deep insert (a document with its lines). Inside another
    /// one, it joins it.
    /// </summary>
    public async Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken = default)
    {
        if (Transaction.Value is not null)
            return await work();
        await using var scope = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
        using var debugged = debug?.Begin();
        // Committing halfway would leave half a document: the transaction belongs to whoever opened it.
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

    /// <summary>
    /// Makes <paramref name="scope"/> the current transaction until disposed, so field validation and this service work in
    /// it (an action's own transaction while its options are validated). Does nothing inside another transaction or without
    /// a scope.
    /// </summary>
    internal static IDisposable Enlist(UnitOfWorkScope? scope)
    {
        if (scope is null || Transaction.Value is not null) return NoEnlistment.Instance;
        Transaction.Value = scope;
        return new Enlistment();
    }

    private sealed class Enlistment : IDisposable
    {
        public void Dispose() => Transaction.Value = null;
    }

    private sealed class NoEnlistment : IDisposable
    {
        public static readonly NoEnlistment Instance = new();
        public void Dispose() { }
    }

    /// <summary>A context for reading: the current transaction's (without closing it) or a new one.</summary>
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

    /// <summary>The rows of a range with its filters and sort; <paramref name="count"/> also requests the total (one more query).</summary>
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
    /// Like <see cref="ListAsync(TableMetadata, ListQuery, bool, CancellationToken)"/> over rows in memory (a temporary
    /// table shown from code) instead of the database: filtered, searched, sorted and paged the same way. The rows are
    /// not read from anywhere, so no table permission is checked; opening the page was.
    /// </summary>
    public async Task<TablePage> ListInMemoryAsync(TableMetadata table, IReadOnlyList<TableEntity> rows, ListQuery query, bool count = true, CancellationToken cancellationToken = default)
    {
        using var me = Me();
        var source = TableSources.AsQueryable(table, rows);
        var page = TableQuery.Apply(source, table, query, time.GetUtcNow());
        var all = count ? Queryable.Count(TableQuery.Restrict(TableQuery.Search(TableQuery.Where(source, table, query.Filters, time.GetUtcNow()), table, query), table, query).Cast<TableEntity>()) : -1;
        List<TableEntity> found = [.. page.Cast<TableEntity>()];
        return new TablePage(found, all) { Warnings = await _computed.ApplyAsync(table, found, cancellationToken: cancellationToken) };
    }

    /// <summary>Like <see cref="TotalsAsync"/> over rows in memory (<see cref="ListInMemoryAsync"/>).</summary>
    public async Task<IReadOnlyList<decimal?>> TotalsInMemoryAsync(TableMetadata table, IReadOnlyList<TableEntity> source, ListQuery query, IReadOnlyList<(FieldMetadata Field, TotalKind Kind)> totals,
        IReadOnlyCollection<Guid>? selection = null, CancellationToken cancellationToken = default)
    {
        using var me = Me();
        var filters = selection is null ? query.Filters : [.. query.Filters, BySystemId(table, selection)];
        var now = time.GetUtcNow();
        var rows = TableQuery.Restrict(TableQuery.Search(TableQuery.Where(TableSources.AsQueryable(table, source), table, filters, now), table, query), table, query);
        var results = new decimal?[totals.Count];
        for (var i = 0; i < totals.Count; i++)
            results[i] = await TableAggregates.TotalAsync(rows, table, totals[i].Field, totals[i].Kind, null, FlowScope.From(table, filters, now), cancellationToken);
        return results;
    }

    /// <summary>
    /// The totals bar under a list, in the order of <paramref name="totals"/>, over the rows matching the filters and search
    /// of <paramref name="query"/> (without its sort or range); with <paramref name="selection"/>, only those rows.
    /// A computed field the caller cannot calculate (<see cref="CanCalculate"/>) gives null, like its column.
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

    /// <summary>How many rows match the filters (for "select all matching").</summary>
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

    /// <summary>The row with that <c>SystemId</c>, or null if it does not exist.</summary>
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
        // A query row is not tracked and has no version: it is read-only.
        if (table.IsQuery)
            return new TableRecord(rows[0], VirtualVersion);
        return new TableRecord(rows[0], context.Entry(rows[0]).Property<uint>(Version).CurrentValue) { Warnings = await _computed.ApplyAsync(table, rows, cancellationToken: cancellationToken) };
    }

    /// <summary>
    /// Whether the caller can read the source table of the computed field. Without that permission the field stays
    /// uncalculated (calculating it requires reading the table the data comes from).
    /// </summary>
    public bool CanCalculate(FieldMetadata field)
        => field.CalculationSources().All(source => _permissions.Can(source.ClrType, TablePermission.Read)) && (!field.IsExtensionField || CanRead(field.Owner));

    /// <summary>Whether the caller can read the companion table of a table extension. Without that permission, its fields stay empty.</summary>
    public bool CanRead(TableMetadata table) => _permissions.Can(table.ClrType, TablePermission.Read);

    /// <summary>
    /// Whether the caller can do that on the table: their table permissions and, if the table has a source
    /// (<see cref="TableSource{TEntity}"/>), that the source grants access and supports the operation. Decides whether the
    /// UI shows "New", "Delete", "Edit list" or an editable card, and whether a page appears in search.
    /// </summary>
    public bool Can(TableMetadata table, TablePermission permission)
    {
        // A query is read-only.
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
    /// Whether the caller can open the page: they can run it and, if its table has a source, the source grants access (the
    /// platform screens, admins only); a wizard's state lives in memory and has no source. Used to filter search and
    /// checked when the page opens.
    /// </summary>
    public bool CanOpen(PageMetadata page)
        => _permissions.CanRun(page.ClrType) && (page.Kind == PageKind.Wizard || (sources?.Find(page.Table) is not { } source ? !page.Table.IsVirtual || sources is null : source.Access));

    /// <summary>A query row cannot be inserted, changed, renamed or deleted (<c>DF0277</c>).</summary>
    private static void RejectQuery(TableMetadata table)
    {
        if (table.IsQuery)
            throw new PlatformException(DotFoundry.Globalization.Translations.T("{0} is a query; a query is read-only.", table.Caption) + " (DF0277)");
    }

    /// <summary>Version of a virtual row: sources have no concurrency control, the last save wins.</summary>
    public const uint VirtualVersion = 0;

    /// <summary>The rows of a virtual table's source, as an in-memory query typed as the table.</summary>
    private async Task<IQueryable> VirtualRowsAsync(TableMetadata table, IReadOnlyList<ListFilter> filters, CancellationToken cancellationToken)
    {
        var rows = await RequireSources().ReadAsync(table, filters, cancellationToken);
        return TableSources.AsQueryable(table, rows);
    }

    private TableSources RequireSources() => sources
        ?? throw new InvalidOperationException("Virtual tables need the TableSources service (AddDotFoundryPlatform registers it).");

    /// <summary>Whether the caller can read the table the field's relation points to (for the card's lookup).</summary>
    public bool CanLookup(FieldMetadata field)
        => field.Relation is null || _permissions.Can(field.Relation.Table.ClrType, TablePermission.Read);

    /// <summary>Same as <see cref="CanLookup(FieldMetadata)"/> with the relation that applies to that row (conditional ones depend on it).</summary>
    public bool CanLookup(FieldMetadata field, TableEntity? row)
        => RelationChecks.RelationFor(field, row is null ? null : EntityTools.Owner(row, field)) is not { } relation || _permissions.Can(relation.Table.ClrType, TablePermission.Read);

    /// <summary>
    /// Renames a row: changes its key to <paramref name="newKey"/> (the <c>[Key]</c> field values, without the company),
    /// checking nobody changed it since <paramref name="version"/>; rows that reference it change with it. Goes through
    /// <c>OnRename</c> and the rename events, not <c>OnModify</c>. Returns the row with its new version.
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
        // A debug session that follows this tab or client records the table hooks of the save.
        using var debugged = debug?.Begin();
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

    /// <summary>Sorting or filtering by a computed field whose source table cannot be read would reveal the data, so it is rejected.</summary>
    private void RequireFlowSources(TableMetadata table, ListQuery query)
    {
        // Search carries its fields in ValueEnd: they are checked like the filters.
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
    /// The related table row a relation field's value points to, or null if it does not exist (the card's lookup shows it;
    /// the foreign key checks the value on save).
    /// </summary>
    public Task<TableEntity?> FindRelatedAsync(FieldMetadata field, object? value, CancellationToken cancellationToken = default)
        => FindRelatedAsync(field, value, null, cancellationToken);

    /// <summary>Same as <see cref="FindRelatedAsync(FieldMetadata, object?, CancellationToken)"/> with the relation that applies to <paramref name="row"/>.</summary>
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
    /// Saves from a page: like <see cref="SaveAsync(TableMetadata, TableEntity, uint?, CancellationToken)"/>, but first
    /// checks the page's and its fields' <c>Editable</c> rules against the stored row, so a change the screen does not
    /// allow cannot come in another way (a draft forced in the browser, the API).
    /// </summary>
    public async Task<TableRecord> SaveAsync(PageMetadata page, TableEntity entity, uint? version, CancellationToken cancellationToken = default)
    {
        if (version is not null && page.HasEditableRules && await FindAsync(page.Table, entity.SystemId, cancellationToken) is { } stored)
        {
            // Method-based conditions look at the page state, which travels with the screen's row.
            Pages.PageStateStore.CopyStamp(page, entity, stored.Entity);
            CheckEditable(page, stored.Entity, entity);
        }
        return await SaveAsync(page.Table, entity, version, cancellationToken);
    }

    /// <summary>Throws if <paramref name="changed"/> changes something the <c>Editable</c> rules do not allow in <paramref name="stored"/>.</summary>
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
    /// Inserts the row (<paramref name="version"/> null) or updates it, checking nobody changed it since it was read;
    /// if someone did, <see cref="DbUpdateConcurrencyException"/>. Returns the row with its new version.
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
            // A source bypasses EntityHooksInterceptor, so the table's field properties are applied here.
            foreach (var rule in table.AllFields.Where(f => f.IsStored && !f.IsSystem && FieldRules.HasRules(f)))
                rule.SetValue(entity, FieldRules.Apply(rule, rule.GetValue(entity)));
            var fields = table.AllFields.Where(f => !f.IsVariable).ToList();
            var sent = fields.Select(f => f.GetValue(entity)).ToList();
            var saved = await RequireSources().WriteAsync(table, operation, entity, cancellationToken);
            if (table.IsVirtual)
            {
                // The caller keeps editing its object: it receives what the source left (its SystemId, the fields it
                // computes), except for fields it changed while the source was saving, which are saved later.
                if (!ReferenceEquals(saved, entity))
                    for (var i = 0; i < fields.Count; i++)
                        if (Same(fields[i].GetValue(entity), sent[i]))
                            fields[i].SetValue(entity, fields[i].GetValue(saved));
                entity.SystemId = saved.SystemId;
                return new TableRecord(entity, VirtualVersion);
            }
            // A normal table: the row the source left, with its version, to keep editing.
            return await FindAsync(table, saved.SystemId, cancellationToken) ?? throw new PlatformException(T("The row no longer exists. It may have been deleted by someone else."));
        }
        // Inside InTransactionAsync, write in its unit of work, which commits at the end; otherwise in its own.
        var shared = Transaction.Value;
        await using var own = shared is null ? await UnitOfWorkScope.BeginAsync(factory, cancellationToken) : null;
        var scope = shared ?? own!;
        // A debug session that follows this tab or client records the table hooks of the save.
        using var debugged = debug?.Begin();
        var entry = scope.Context.Entry(entity);
        if (version is null)
        {
            entry.State = EntityState.Added;
        }
        else
        {
            // The row arrives detached (from the card, list or API) and is written whole; its original values are the
            // database's, so hooks and subscribers get the previous value (IDataContext.OriginalAsync).
            entry.State = EntityState.Modified;
            if (await entry.GetDatabaseValuesAsync(cancellationToken) is { } stored)
                entry.OriginalValues.SetValues(stored);
            entry.Property(Version).OriginalValue = version.Value;
        }
        // Table hooks run with the caller's permissions plus the indirect permissions the table declares.
        using var frame = DotFoundry.Data.CodeFrame.Enter(scope.Context, _permissions is AllowAllPermissions ? null : _permissions);
        try
        {
            if (own is not null) await own.CompleteAsync(cancellationToken);
            else await scope.Context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } violation)
        {
            // A unique secondary key ([Unique], [Index(Unique = true)]), own or from a table extension: shown on its first field.
            if (UniqueIndex(table, violation.ConstraintName) is { } index)
                throw UniqueViolation(index, entity);
            // Duplicate primary key: PostgreSQL's message is useless to the user (and hides the details).
            var key = string.Join(" · ", table.BusinessKey.Select(k => k.GetValue(entity)));
            throw new PlatformException(T("{0} '{1}' already exists.", table.Caption, key));
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.StringDataRightTruncation })
        {
            // Safety net: a text longer than its column that slipped past FieldRules (a column shorter than its
            // [MaxLength], a value written via SQL). PostgreSQL does not say which column, so look for the text that does not fit.
            throw TooLong(table, entity);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } violation)
        {
            // A relation's foreign key: the value does not exist in the related table. Shown on the field.
            // Also covers fields from its table extensions (the foreign key belongs to the companion table).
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
    /// PostgreSQL error 22001 (value too long) translated: on the first text field whose value exceeds its
    /// <c>[MaxLength]</c>, with the rule's message; if none does, a readable table error.
    /// </summary>
    public static PlatformException TooLong(TableMetadata table, TableEntity entity)
    {
        foreach (var field in table.AllFields.Where(f => f.IsStored && f.MaxLength is not null))
            if (field.GetValue(entity) is string text && FieldRules.Check(field, text) is { } message)
                return new FieldValidationException(field.Key, message);
        return new PlatformException(T("A text value is too long for its field in {0}.", table.Caption));
    }

    /// <summary>The unique secondary key of the table or its extensions with that index name, or null.</summary>
    public static IndexMetadata? UniqueIndex(TableMetadata table, string? name)
        => name is null ? null : table.Indexes.Concat(table.Extensions.SelectMany(e => e.Indexes)).FirstOrDefault(i => i.Unique && i.Name == name);

    /// <summary>The error for a duplicate secondary key, on its first field: "There is already a document with External Id 'X'".</summary>
    public static FieldValidationException UniqueViolation(IndexMetadata index, TableEntity entity)
    {
        var table = index.Fields[0].Owner.Extends ?? index.Fields[0].Owner;
        var values = string.Join(" · ", index.Fields.Select(f => f.GetValue(entity)));
        var captions = string.Join(", ", index.Fields.Select(f => f.Caption));
        return new FieldValidationException(index.Fields[0].Key, T("There is already a {0} with {1} '{2}'.", table.Caption.ToLowerInvariant(), captions, values));
    }

    /// <summary>
    /// Maximum rows a bulk operation deletes: they go through their hooks in a single transaction, so more would mean
    /// memory and long locks; above it, it is rejected with <c>DF0384</c>.
    /// </summary>
    public const int MaxBulkRows = 10_000;

    /// <summary>Deletes the rows matching the filters (the whole selection, including rows not on screen), going through <c>OnDelete</c>.</summary>
    public Task<int> DeleteAsync(TableMetadata table, IReadOnlyList<ListFilter> filters, CancellationToken cancellationToken = default)
        => DeleteAsync(table, filters, isCurrent: null, cancellationToken);

    /// <summary>
    /// Deletes the row read as <paramref name="version"/> (its <c>xmin</c>, as the card or the API read it): if someone
    /// changed it since, nothing is deleted and <see cref="ConcurrentChangeException"/> (<c>DF0382</c>) is thrown.
    /// </summary>
    public Task<int> DeleteAsync(TableMetadata table, Guid systemId, uint version, CancellationToken cancellationToken = default)
        => DeleteAsync(table, [BySystemId(table, [systemId])], (context, row) => (uint?)context.Entry(row).Property(Version).CurrentValue == version, cancellationToken);

    /// <summary>
    /// Deletes the rows as they were read (a list's selection): each one must still have the <c>SystemModifiedAt</c> of
    /// <paramref name="rows"/>; if someone changed any of them since, nothing is deleted and
    /// <see cref="ConcurrentChangeException"/> (<c>DF0382</c>) is thrown. Rows deleted meanwhile are skipped.
    /// </summary>
    public Task<int> DeleteAsync(TableMetadata table, IReadOnlyCollection<TableEntity> rows, CancellationToken cancellationToken = default)
    {
        if (rows.Count == 0) return Task.FromResult(0);
        var read = rows.GroupBy(r => r.SystemId).ToDictionary(g => g.Key, g => g.First().SystemModifiedAt);
        return DeleteAsync(table, [BySystemId(table, read.Keys)], (_, row) => read.TryGetValue(row.SystemId, out var modified) && modified == row.SystemModifiedAt, cancellationToken);
    }

    /// <summary>The error for a row someone changed after it was read.</summary>
    public static ConcurrentChangeException ChangedSinceRead(Exception? cause = null)
        => new(T("Someone else changed this record while you were working with it. Reload it and try again.") + $" ({HardeningErrors.ConcurrentChange})",
            cause ?? new DbUpdateConcurrencyException("The row changed after it was read."));

    private async Task<int> DeleteAsync(TableMetadata table, IReadOnlyList<ListFilter> filters, Func<PlatformDbContext, TableEntity, bool>? isCurrent, CancellationToken cancellationToken)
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
        // Inside InTransactionAsync (an atomic $batch group), delete in its unit of work; otherwise in its own.
        var shared = Transaction.Value;
        await using var own = shared is null ? await UnitOfWorkScope.BeginAsync(factory, cancellationToken) : null;
        var scope = shared ?? own!;
        // A debug session that follows this tab or client records the table hooks of the save.
        using var debugged = debug?.Begin();
        var rows = await TableQuery.ToListAsync(TableQuery.Where(scope.Context.Query(table), table, filters, time.GetUtcNow(), scope.Context.Query), MaxBulkRows, cancellationToken);
        // The rows are loaded with their xmin: a change after this point makes the DELETE fail on its concurrency token.
        if (isCurrent is not null && rows.Any(row => !isCurrent(scope.Context, row)))
            throw ChangedSinceRead();
        scope.Context.RemoveRange(rows);
        // Table hooks run with the caller's permissions plus the indirect permissions the table declares.
        using var frame = DotFoundry.Data.CodeFrame.Enter(scope.Context, _permissions is AllowAllPermissions ? null : _permissions);
        try
        {
            if (own is not null) await own.CompleteAsync(cancellationToken);
            else await scope.Context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation } violation)
        {
            // PostgreSQL 18 reports an ON DELETE RESTRICT key with 23001 (restrict_violation); up to 17, with 23503.
            // A relation with OnDelete = Restrict: some row in another table still points to one being deleted.
            var referencing = scope.Context.Metadata.Tables.SelectMany(t => t.Relations.Select(f => (Table: t, Field: f)))
                .FirstOrDefault(r => r.Field.Relation!.ConstraintName == violation.ConstraintName);
            if (referencing.Field is null) throw;
            throw new PlatformException(rows.Count == 1
                ? T("The row cannot be deleted because {0} rows still refer to it ({1}).", (referencing.Table.Extends ?? referencing.Table).Caption, referencing.Field.Caption)
                : T("A row cannot be deleted because {0} rows still refer to it ({1}).", (referencing.Table.Extends ?? referencing.Table).Caption, referencing.Field.Caption));
        }
        catch (DbUpdateConcurrencyException ex) when (isCurrent is not null)
        {
            throw ChangedSinceRead(ex);
        }
        catch (Exception ex) when (UserErrors.Locked(ex, table) is { } locked)
        {
            throw locked;
        }
        return rows.Count;
    }

    /// <summary>Deletes the rows with those <c>SystemId</c> values.</summary>
    public Task<int> DeleteAsync(TableMetadata table, IReadOnlyCollection<Guid> systemIds, CancellationToken cancellationToken = default)
        => systemIds.Count == 0 ? Task.FromResult(0) : DeleteAsync(table, [BySystemId(table, systemIds)], cancellationToken);

    /// <summary>Filter "SystemId is one of these".</summary>
    public static ListFilter BySystemId(TableMetadata table, IEnumerable<Guid> systemIds)
        => TableQuery.AnyOf(table.Field(nameof(TableEntity.SystemId)), systemIds.Cast<object>());
}
