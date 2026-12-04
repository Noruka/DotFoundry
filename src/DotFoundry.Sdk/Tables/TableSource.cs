using DotFoundry.Extensions;

namespace DotFoundry.Tables;

/// <summary>
/// Provides and saves the rows of a table, registered in the services with <c>AddTableSource</c> (the platform) or in
/// <c>IExtensionStartup.ConfigureServices</c> (an extension). It lets system screens be normal pages even though their
/// data is not in the environment database (users, companies, permission sets):
/// <list type="bullet">
/// <item>On a <see cref="TableType.Virtual"/> table it is mandatory and does everything: <see cref="ReadAsync"/> returns
/// the rows (the platform filters, sorts and pages in memory) and the write methods it overrides decide what can be
/// done: without <see cref="InsertAsync"/> there is no "New", without <see cref="DeleteAsync"/> no "Delete".</item>
/// <item>On a normal table it is optional: reads still come from PostgreSQL and the writes it overrides replace the EF
/// Core save (creating a company runs the per-company installs; deleting it deletes its data).</item>
/// </list>
/// The triggers without data access (<c>OnInsert</c>, <c>OnModify</c>, <c>OnDelete</c>) run before the source is
/// called; table permissions are checked as on a normal table and <see cref="CanAccess"/> adds the source's own
/// condition (platform administrators only). It is created in the acting user's scope: it receives its services and its
/// <see cref="ICurrentUser"/> through the constructor. Throw a user-facing error as <see cref="PlatformException"/>.
/// </summary>
public abstract class TableSource<TEntity> : ITableSource where TEntity : TableEntity
{
    /// <summary>
    /// The rows the acting user can see. <paramref name="query"/> carries the request's equality filters (a subpage
    /// link, a card's key) in case the source wants to read less; the platform reapplies every filter to what it
    /// returns, so returning extra rows is not an error.
    /// </summary>
    public virtual Task<IReadOnlyList<TEntity>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => throw new NotSupportedException($"{GetType().Name} does not read rows: only a virtual table's source does.");

    /// <summary>
    /// Inserts the row and returns the saved one (with whatever the source computed: an id, a secret shown once).
    /// </summary>
    public virtual Task<TEntity> InsertAsync(TEntity row, CancellationToken cancellationToken) => throw NotSupported(TableOperations.Insert);

    /// <summary>Saves the changes to an existing row and returns the saved one.</summary>
    public virtual Task<TEntity> ModifyAsync(TEntity row, CancellationToken cancellationToken) => throw NotSupported(TableOperations.Modify);

    /// <summary>Deletes the row.</summary>
    public virtual Task DeleteAsync(TEntity row, CancellationToken cancellationToken) => throw NotSupported(TableOperations.Delete);

    /// <summary>
    /// Whether the acting user can use the table, in addition to their table permissions. Without access, its pages do
    /// not appear in search and cannot be opened. Yes by default.
    /// </summary>
    public virtual bool CanAccess(ICurrentUser user) => true;

    /// <summary>
    /// What can be done with the table. By default, on a virtual table, read plus the writes the source overrides; on a
    /// normal table, everything (what the source does not override, EF Core does). Override it to remove an operation:
    /// extension packages are not inserted by hand, they are uploaded with an action.
    /// </summary>
    public virtual TableOperations Operations => typeof(TEntity).GetCustomAttributes(typeof(TableAttribute), false) is [TableAttribute { Type: TableType.Virtual }]
        ? TableOperations.Read | Implemented
        : TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    /// <summary>The operations the source overrides (the ones it performs instead of EF Core).</summary>
    public TableOperations Implemented => _implemented ??= Detect();

    private TableOperations? _implemented;

    private TableOperations Detect()
    {
        var result = TableOperations.None;
        foreach (var (name, operation) in new[] { (nameof(ReadAsync), TableOperations.Read), (nameof(InsertAsync), TableOperations.Insert), (nameof(ModifyAsync), TableOperations.Modify), (nameof(DeleteAsync), TableOperations.Delete) })
        {
            var method = GetType().GetMethods().First(m => m.Name == name && m.GetBaseDefinition().DeclaringType == typeof(TableSource<TEntity>));
            if (method.DeclaringType != typeof(TableSource<TEntity>))
                result |= operation;
        }
        return result;
    }

    private NotSupportedException NotSupported(TableOperations operation) => new($"{GetType().Name} does not support {operation}.");

    Type ITableSource.EntityType => typeof(TEntity);

    async Task<IReadOnlyList<TableEntity>> ITableSource.ReadAsync(TableSourceQuery query, CancellationToken cancellationToken) => await ReadAsync(query, cancellationToken);

    async Task<TableEntity> ITableSource.InsertAsync(TableEntity row, CancellationToken cancellationToken) => await InsertAsync((TEntity)row, cancellationToken);

    async Task<TableEntity> ITableSource.ModifyAsync(TableEntity row, CancellationToken cancellationToken) => await ModifyAsync((TEntity)row, cancellationToken);

    Task ITableSource.DeleteAsync(TableEntity row, CancellationToken cancellationToken) => DeleteAsync((TEntity)row, cancellationToken);
}

/// <summary>A table's source without a static type, as the platform uses it.</summary>
public interface ITableSource
{
    Type EntityType { get; }
    TableOperations Operations { get; }
    TableOperations Implemented { get; }
    bool CanAccess(ICurrentUser user);
    Task<IReadOnlyList<TableEntity>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken);
    Task<TableEntity> InsertAsync(TableEntity row, CancellationToken cancellationToken);
    Task<TableEntity> ModifyAsync(TableEntity row, CancellationToken cancellationToken);
    Task DeleteAsync(TableEntity row, CancellationToken cancellationToken);
}

/// <summary>Operations of a <see cref="TableSource{TEntity}"/>.</summary>
[Flags]
public enum TableOperations
{
    None = 0,
    Read = 1,
    Insert = 2,
    Modify = 4,
    Delete = 8,
}

/// <summary>
/// What the platform knows about the request when it reads from a source: the values fixed by equality (a subpage
/// link, a card's key, <c>SystemId</c> when looking up a row), by property name.
/// </summary>
public sealed class TableSourceQuery
{
    public static TableSourceQuery All { get; } = new(new Dictionary<string, object?>());

    public TableSourceQuery(IReadOnlyDictionary<string, object?> equalities) => Equalities = equalities;

    public IReadOnlyDictionary<string, object?> Equalities { get; }

    /// <summary>The value fixed for the property, if the request filters it by equality.</summary>
    public bool TryGet<T>(string property, out T value)
    {
        if (Equalities.TryGetValue(property, out var raw) && raw is T typed)
        {
            value = typed;
            return true;
        }
        value = default!;
        return false;
    }
}
