using System.Linq.Expressions;
using System.Reflection;

namespace DotFoundry.Linq;

/// <summary>
/// Lo que ejecuta una consulta de <c>IDataContext.Query</c> sin bloquear el hilo. La plataforma lo implementa en su proveedor de
/// consultas; las extensiones usan los operadores de <see cref="AsyncQueryable"/>, no esta interfaz.
/// </summary>
public interface IAsyncQueryExecutor
{
    /// <summary>Ejecuta una expresión que devuelve un valor (<c>Count</c>, <c>FirstOrDefault</c>, <c>Sum</c>…).</summary>
    Task<TResult> ExecuteValueAsync<TResult>(Expression expression, CancellationToken cancellationToken);

    /// <summary>Recorre las filas de una consulta.</summary>
    IAsyncEnumerable<T> EnumerateAsync<T>(Expression expression, CancellationToken cancellationToken);
}

/// <summary>
/// Operadores asíncronos para las consultas de <c>IDataContext.Query</c> (03/12/2026): <c>await data.Query&lt;Customer&gt;().Where(…).ToListAsync()</c>.
/// Están en su propio espacio de nombres (<c>using DotFoundry.Linq;</c>). Sobre una consulta en memoria (las pruebas, una
/// tabla virtual) se ejecutan sin más.
/// </summary>
public static class AsyncQueryable
{
    public static async Task<List<T>> ToListAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Provider is not IAsyncQueryExecutor executor)
            return [.. source];
        var list = new List<T>();
        await foreach (var item in executor.EnumerateAsync<T>(source.Expression, cancellationToken).WithCancellation(cancellationToken))
            list.Add(item);
        return list;
    }

    public static async Task<T[]> ToArrayAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default)
        => [.. await source.ToListAsync(cancellationToken)];

    public static async Task<Dictionary<TKey, T>> ToDictionaryAsync<T, TKey>(this IQueryable<T> source, Func<T, TKey> key, CancellationToken cancellationToken = default)
        where TKey : notnull
        => (await source.ToListAsync(cancellationToken)).ToDictionary(key);

    public static async Task<Dictionary<TKey, TValue>> ToDictionaryAsync<T, TKey, TValue>(this IQueryable<T> source, Func<T, TKey> key, Func<T, TValue> value,
        CancellationToken cancellationToken = default) where TKey : notnull
        => (await source.ToListAsync(cancellationToken)).ToDictionary(key, value);

    public static Task<T?> FirstOrDefaultAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default)
        => Value<T, T?>(source, nameof(Queryable.FirstOrDefault), null, cancellationToken);

    public static Task<T?> FirstOrDefaultAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default)
        => Value<T, T?>(source, nameof(Queryable.FirstOrDefault), predicate, cancellationToken);

    public static Task<T> FirstAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default)
        => Value<T, T>(source, nameof(Queryable.First), null, cancellationToken);

    public static Task<T> FirstAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default)
        => Value<T, T>(source, nameof(Queryable.First), predicate, cancellationToken);

    public static Task<T?> SingleOrDefaultAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>>? predicate = null, CancellationToken cancellationToken = default)
        => Value<T, T?>(source, nameof(Queryable.SingleOrDefault), predicate, cancellationToken);

    public static Task<int> CountAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default)
        => Value<T, int>(source, nameof(Queryable.Count), null, cancellationToken);

    public static Task<int> CountAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default)
        => Value<T, int>(source, nameof(Queryable.Count), predicate, cancellationToken);

    public static Task<bool> AnyAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default)
        => Value<T, bool>(source, nameof(Queryable.Any), null, cancellationToken);

    public static Task<bool> AnyAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default)
        => Value<T, bool>(source, nameof(Queryable.Any), predicate, cancellationToken);

    public static Task<decimal> SumAsync<T>(this IQueryable<T> source, Expression<Func<T, decimal>> selector, CancellationToken cancellationToken = default)
        => Aggregate<T, decimal>(source, nameof(Queryable.Sum), selector, cancellationToken);

    public static Task<decimal?> SumAsync<T>(this IQueryable<T> source, Expression<Func<T, decimal?>> selector, CancellationToken cancellationToken = default)
        => Aggregate<T, decimal?>(source, nameof(Queryable.Sum), selector, cancellationToken);

    public static Task<int> SumAsync<T>(this IQueryable<T> source, Expression<Func<T, int>> selector, CancellationToken cancellationToken = default)
        => Aggregate<T, int>(source, nameof(Queryable.Sum), selector, cancellationToken);

    public static Task<long> SumAsync<T>(this IQueryable<T> source, Expression<Func<T, long>> selector, CancellationToken cancellationToken = default)
        => Aggregate<T, long>(source, nameof(Queryable.Sum), selector, cancellationToken);

    public static Task<double> SumAsync<T>(this IQueryable<T> source, Expression<Func<T, double>> selector, CancellationToken cancellationToken = default)
        => Aggregate<T, double>(source, nameof(Queryable.Sum), selector, cancellationToken);

    /// <summary>El mínimo de <paramref name="selector"/>; sin filas, null si el selector es anulable (<c>x =&gt; (decimal?)x.Amount</c>).</summary>
    public static Task<TResult> MinAsync<T, TResult>(this IQueryable<T> source, Expression<Func<T, TResult>> selector, CancellationToken cancellationToken = default)
        => Extreme<T, TResult>(source, nameof(Queryable.Min), selector, cancellationToken);

    /// <summary>El máximo de <paramref name="selector"/>; sin filas, null si el selector es anulable (<c>x =&gt; (decimal?)x.Amount</c>).</summary>
    public static Task<TResult> MaxAsync<T, TResult>(this IQueryable<T> source, Expression<Func<T, TResult>> selector, CancellationToken cancellationToken = default)
        => Extreme<T, TResult>(source, nameof(Queryable.Max), selector, cancellationToken);

    private static Task<TResult> Value<T, TResult>(IQueryable<T> source, string name, Expression<Func<T, bool>>? predicate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var method = typeof(Queryable).GetMethods()
            .Single(m => m.Name == name && m.GetParameters().Length == (predicate is null ? 1 : 2)
                && (predicate is null || m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2))
            .MakeGenericMethod(typeof(T));
        Expression call = predicate is null
            ? Expression.Call(method, source.Expression)
            : Expression.Call(method, source.Expression, Expression.Quote(predicate));
        return Execute<TResult>(source, call, cancellationToken);
    }

    private static Task<TResult> Aggregate<T, TResult>(IQueryable<T> source, string name, LambdaExpression selector, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var method = typeof(Queryable).GetMethods()
            .Single(m => m.Name == name && m.IsGenericMethodDefinition && m.GetParameters().Length == 2
                && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments() is [_, var result] && result == typeof(TResult))
            .MakeGenericMethod(typeof(T));
        return Execute<TResult>(source, Expression.Call(method, source.Expression, Expression.Quote(selector)), cancellationToken);
    }

    private static Task<TResult> Extreme<T, TResult>(IQueryable<T> source, string name, LambdaExpression selector, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var method = typeof(Queryable).GetMethods()
            .Single(m => m.Name == name && m.GetParameters().Length == 2 && m.GetGenericArguments().Length == 2 && m.GetParameters()[1].ParameterType.IsGenericType
                && m.GetParameters()[1].ParameterType.GetGenericTypeDefinition() == typeof(Expression<>))
            .MakeGenericMethod(typeof(T), selector.ReturnType);
        return Execute<TResult>(source, Expression.Call(method, source.Expression, Expression.Quote(selector)), cancellationToken);
    }

    private static Task<TResult> Execute<TResult>(IQueryable source, Expression expression, CancellationToken cancellationToken)
        => source.Provider is IAsyncQueryExecutor executor
            ? executor.ExecuteValueAsync<TResult>(expression, cancellationToken)
            : Task.FromResult(source.Provider.Execute<TResult>(expression));
}
