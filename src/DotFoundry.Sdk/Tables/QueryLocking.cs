using System.Linq.Expressions;
using System.Reflection;

namespace DotFoundry.Tables;

/// <summary>Qué hace una lectura con bloqueo (<see cref="QueryLocking.ForUpdate{T}"/>) si otra sesión tiene la fila.</summary>
public enum LockWait
{
    /// <summary>Espera a que la suelte, como mucho la espera máxima del entorno (<c>DotFoundry:Data:LockTimeout</c>, 10 s).</summary>
    Wait,
    /// <summary>No espera: error al momento (<c>NOWAIT</c>).</summary>
    NoWait,
    /// <summary>Se salta las filas bloqueadas y devuelve las libres (<c>SKIP LOCKED</c>), para repartir una cola.</summary>
    SkipLocked,
}

/// <summary>Lecturas que bloquean filas hasta el final de la transacción (03/12/2026).</summary>
public static class QueryLocking
{
    /// <summary>
    /// Los métodos que marcan la consulta, uno por espera (EF Core convierte las constantes en parámetros y la marca tiene que
    /// verse al compilar la consulta); la plataforma los quita y añade <c>FOR UPDATE</c>. No se llaman directamente.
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
    /// Bloquea las filas que devuelve esta consulta hasta el final de la transacción (o el siguiente
    /// <see cref="IDataContext.CommitAsync"/>): otra sesión que quiera cambiarlas o leerlas con bloqueo espera. Solo sobre
    /// <see cref="IDataContext.Query{TEntity}()"/>, y no con <c>Count</c>, <c>Sum</c>, <c>Any</c>, <c>GroupBy</c> ni
    /// <c>Distinct</c>: PostgreSQL no bloquea filas de un agregado (<c>DF0193</c>).
    /// </summary>
    public static IQueryable<T> ForUpdate<T>(this IQueryable<T> source, LockWait wait = LockWait.Wait)
    {
        ArgumentNullException.ThrowIfNull(source);
        // En memoria (las filas de una tabla virtual) no hay nada que bloquear.
        if (source is EnumerableQuery) return source;
        var marker = Markers.First(m => m.Value == wait).Key;
        return source.Provider.CreateQuery<T>(Expression.Call(null, marker.MakeGenericMethod(typeof(T)), source.Expression));
    }
}
