using System.Linq.Expressions;
using System.Reflection;

namespace DotFoundry.Tables;

/// <summary>
/// What a locking read (<see cref="QueryLocking.ForUpdate{T}"/>) does when another session holds the row.
/// </summary>
public enum LockWait
{
    /// <summary>
    /// Waits for the lock, at most the environment's lock timeout (<c>DotFoundry:Data:LockTimeout</c>, 10 s).
    /// </summary>
    Wait,
    /// <summary>Does not wait: fails immediately (<c>NOWAIT</c>).</summary>
    NoWait,
    /// <summary>Skips locked rows and returns the free ones (<c>SKIP LOCKED</c>), to share out a queue.</summary>
    SkipLocked,
}

/// <summary>Reads that lock rows until the end of the transaction.</summary>
public static class QueryLocking
{
    /// <summary>
    /// Marker methods, one per wait mode (EF Core turns constants into parameters, and the marker has to be visible when
    /// the query is compiled); the platform strips them and adds <c>FOR UPDATE</c>. Not meant to be called directly.
    /// </summary>
    public static IReadOnlyDictionary<MethodInfo, LockWait> Markers { get; } = new Dictionary<MethodInfo, LockWait>
    {
        [typeof(QueryLocking).GetMethod(nameof(LockedWait))!] = LockWait.Wait,
        [typeof(QueryLocking).GetMethod(nameof(LockedNoWait))!] = LockWait.NoWait,
        [typeof(QueryLocking).GetMethod(nameof(LockedSkipLocked))!] = LockWait.SkipLocked,
    };

    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static IQueryable<T> LockedWait<T>(IQueryable<T> source) => throw new NotSupportedException("Use ForUpdate().");
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static IQueryable<T> LockedNoWait<T>(IQueryable<T> source) => throw new NotSupportedException("Use ForUpdate().");
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static IQueryable<T> LockedSkipLocked<T>(IQueryable<T> source) => throw new NotSupportedException("Use ForUpdate().");

    /// <summary>
    /// Locks the rows this query returns until the end of the transaction (or the next
    /// <see cref="IDataContext.CommitAsync"/>): another session that wants to change them or read them with a lock waits.
    /// Only on <see cref="IDataContext.Query{TEntity}()"/>, and not with <c>Count</c>, <c>Sum</c>, <c>Any</c>,
    /// <c>GroupBy</c> or <c>Distinct</c>: PostgreSQL does not lock the rows of an aggregate (<c>DF0193</c>).
    /// </summary>
    public static IQueryable<T> ForUpdate<T>(this IQueryable<T> source, LockWait wait = LockWait.Wait)
    {
        ArgumentNullException.ThrowIfNull(source);
        // In memory (the rows of a virtual table) there is nothing to lock.
        if (source is EnumerableQuery) return source;
        var marker = Markers.First(m => m.Value == wait).Key;
        return source.Provider.CreateQuery<T>(Expression.Call(null, marker.MakeGenericMethod(typeof(T)), source.Expression));
    }
}
