#pragma warning disable EF1001 // EntityQueryProvider is EF Core internal API, but public and designed to be extended.
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.Internal;

namespace DotFoundry.Data;

/// <summary>
/// Query provider of <see cref="DataContext"/>: before running a query, if the context has unwritten changes, it
/// saves them (<c>SaveChanges</c> inside the unit of work's transaction) so the query sees them.
/// This way an action can add rows and query them, or change a status and count by it, without calling
/// <c>SaveChangesAsync</c> in between. It does not save
/// while the save itself is in progress (a hook or a subscriber that queries): then the query sees the database as is.
/// It is an <see cref="EntityQueryProvider"/>, so <c>AsNoTracking</c>, <c>Include</c> and EF Core's async methods keep working.
/// </summary>
public sealed class PendingChangesQueryProvider(PlatformDbContext context) : EntityQueryProvider(context.GetService<IQueryCompiler>()), DotFoundry.Linq.IAsyncQueryExecutor
{
    // The SDK async operators (DotFoundry.Linq.AsyncQueryable) come through here, with pending changes saved first.
    Task<TResult> DotFoundry.Linq.IAsyncQueryExecutor.ExecuteValueAsync<TResult>(Expression expression, CancellationToken cancellationToken)
        => ExecuteAsync<Task<TResult>>(expression, cancellationToken);

    IAsyncEnumerable<T> DotFoundry.Linq.IAsyncQueryExecutor.EnumerateAsync<T>(Expression expression, CancellationToken cancellationToken)
        => ExecuteAsync<IAsyncEnumerable<T>>(expression, cancellationToken);

    private static readonly MethodInfo FlushThenTaskMethod = typeof(PendingChangesQueryProvider).GetMethod(nameof(FlushThenTaskAsync), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly MethodInfo FlushThenEnumerateMethod = typeof(PendingChangesQueryProvider).GetMethod(nameof(FlushThenEnumerate), BindingFlags.NonPublic | BindingFlags.Instance)!;

    private bool HasPending => context.SavingDepth == 0 && context.ChangeTracker.HasChanges();

    public override TResult Execute<TResult>(Expression expression)
    {
        if (HasPending) context.SaveChanges();
        return base.Execute<TResult>(expression);
    }

    public override object Execute(Expression expression)
    {
        if (HasPending) context.SaveChanges();
        return base.Execute(expression);
    }

    public override TResult ExecuteAsync<TResult>(Expression expression, CancellationToken cancellationToken = default)
    {
        if (!HasPending) return base.ExecuteAsync<TResult>(expression, cancellationToken);
        var type = typeof(TResult);
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
            return (TResult)FlushThenTaskMethod.MakeGenericMethod(type.GetGenericArguments()[0]).Invoke(this, [expression, cancellationToken])!;
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>))
            return (TResult)FlushThenEnumerateMethod.MakeGenericMethod(type.GetGenericArguments()[0]).Invoke(this, [expression, cancellationToken])!;
        context.SaveChanges();
        return base.ExecuteAsync<TResult>(expression, cancellationToken);
    }

    private async Task<T> FlushThenTaskAsync<T>(Expression expression, CancellationToken cancellationToken)
    {
        await context.SaveChangesAsync(cancellationToken);
        return await base.ExecuteAsync<Task<T>>(expression, cancellationToken);
    }

    private async IAsyncEnumerable<T> FlushThenEnumerate<T>(Expression expression, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await context.SaveChangesAsync(cancellationToken);
        await foreach (var item in base.ExecuteAsync<IAsyncEnumerable<T>>(expression, cancellationToken).WithCancellation(cancellationToken))
            yield return item;
    }
}
