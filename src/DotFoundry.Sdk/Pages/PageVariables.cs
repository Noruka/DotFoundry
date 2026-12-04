using DotFoundry.Extensions;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>
/// Variable de página, que se calcula al leer cada registro: una propiedad
/// pública de la clase de la página que se calcula por fila (<see cref="IAfterGetRecord{TEntity}"/>) y se pinta como columna
/// o campo de solo lectura con <c>Variable(() =&gt; Propiedad)</c>. No existe en la base de datos, así que no se ordena ni se
/// filtra por ella (para eso están los campos calculados).
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = true)]
public sealed class PageVariableAttribute : Attribute;

/// <summary>
/// Lo que recibe el código que calcula las variables de una página: el acceso a datos de la plataforma (de solo lectura:
/// lo que se cambie no se guarda), el usuario, la fecha de hoy y la cancelación.
/// </summary>
public sealed class RecordContext(IDataContext data, ICurrentUser user, DateTimeOffset now, CancellationToken cancellationToken)
{
    public IDataContext Data { get; } = data;
    public ICurrentUser User { get; } = user;

    /// <summary>Ahora, del reloj de la plataforma (<c>TimeProvider</c>), en UTC.</summary>
    public DateTimeOffset Now { get; } = now;

    /// <summary>La fecha de hoy.</summary>
    public DateOnly Today { get; } = DateOnly.FromDateTime(now.UtcDateTime);

    public CancellationToken CancellationToken { get; } = cancellationToken;
}

/// <summary>
/// La página calcula sus variables por fila: el runtime la llama con cada fila del tramo
/// que carga (una página de la lista, la fila de la ficha o del FactBox) y guarda el valor de cada
/// <see cref="PageVariableAttribute"/> para esa fila. Antes de cada fila las variables vuelven a su valor inicial. En la
/// ficha se repite cada vez que se guarda un campo.
/// </summary>
public interface IAfterGetRecord<in TEntity> where TEntity : TableEntity
{
    Task OnAfterGetRecordAsync(TEntity record, RecordContext context);
}

/// <summary>
/// Una sola llamada con todas las filas del tramo antes de <see cref="IAfterGetRecord{TEntity}.OnAfterGetRecordAsync"/>,
/// para leer otras tablas con una consulta en vez de una por fila (y guardar el resultado en campos privados de la página).
/// </summary>
public interface IAfterGetRecords<TEntity> where TEntity : TableEntity
{
    Task OnAfterGetRecordsAsync(IReadOnlyList<TEntity> records, RecordContext context);
}
