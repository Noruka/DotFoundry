#pragma warning disable EF1001 // EntityQueryProvider es API interna de EF Core, pero pública y pensada para extenderse.
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.Internal;

namespace DotFoundry.Data;

/// <summary>
/// Proveedor de consultas de <see cref="DataContext"/>: antes de ejecutar una consulta, si el contexto tiene cambios sin
/// escribir, los guarda (<c>SaveChanges</c> dentro de la transacción de la unidad de trabajo) para que la consulta los vea.
/// Así una acción puede añadir filas y consultarlas, o cambiar un estado y contar por él, sin llamar a
/// <c>SaveChangesAsync</c> entre medias (Shiruka, 15/10/2026: «un middleware para guardar los cambios pendientes»). No guarda
/// mientras el propio guardado está en marcha (un gancho o un suscriptor que consulta): ahí la consulta ve la base tal cual.
/// Es un <see cref="EntityQueryProvider"/>, así que <c>AsNoTracking</c>, <c>Include</c> y los métodos asíncronos de EF Core siguen funcionando.
/// </summary>
public sealed class PendingChangesQueryProvider(PlatformDbContext context) : EntityQueryProvider(context.GetService<IQueryCompiler>()), DotFoundry.Linq.IAsyncQueryExecutor
{
    // Los operadores asíncronos del SDK (DotFoundry.Linq.AsyncQueryable) llegan por aquí, con lo pendiente guardado antes.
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
