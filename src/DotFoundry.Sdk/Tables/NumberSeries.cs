namespace DotFoundry.Tables;

/// <summary>
/// El campo se numera con una serie numérica: al insertar una fila con el
/// campo vacío, la plataforma toma el siguiente número de la serie cuyo código guarda el campo <paramref name="setupField"/>
/// de la tabla de configuración <paramref name="setupType"/> (<c>[NumberSeries(typeof(CrmSetup), nameof(CrmSetup.AccountNos))]</c>).
/// Si el usuario escribe el número, la serie tiene que admitir números manuales. Solo en un campo de texto de la clave
/// primaria; la configuración es una <see cref="SetupTable"/> y su campo, de texto (<c>DF0081</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = true, AllowMultiple = false)]
public sealed class NumberSeriesAttribute(Type setupType, string setupField) : Attribute
{
    public Type SetupType { get; } = setupType;
    public string SetupField { get; } = setupField;
}

/// <summary>
/// El campo guarda el código de una serie numérica (el «Account Nos.» de una tabla de configuración): en la ficha se elige
/// de la lista de series de la empresa, como una relación con la tabla de series de la plataforma (que una extensión no
/// puede nombrar con <c>[TableRelation]</c> porque solo referencia el SDK).
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = true, AllowMultiple = false)]
public sealed class NoSeriesCodeAttribute : Attribute
{
}

/// <summary>
/// Las series numéricas del entorno (tablas <c>no_series</c>, <c>no_series_line</c> y <c>no_series_relationship</c>, por
/// empresa). Se recibe por inyección en acciones, suscriptores y jobs; los
/// campos con <see cref="NumberSeriesAttribute"/> no lo necesitan. Sin huecos: el número se reserva en la transacción de
/// quien lo pide (la línea de la serie queda bloqueada hasta el commit), salvo en las líneas con «Allow Gaps», que se
/// confirman aparte y no esperan.
/// </summary>
public interface INumberSeries
{
    /// <summary>El siguiente número de la serie en esa fecha (hoy si no se da) y lo marca como usado.</summary>
    Task<string> GetNextNoAsync(string seriesCode, DateOnly? date = null, CancellationToken cancellationToken = default);

    /// <summary>El número que daría <see cref="GetNextNoAsync"/>, sin usarlo.</summary>
    Task<string> PeekNextNoAsync(string seriesCode, DateOnly? date = null, CancellationToken cancellationToken = default);

    /// <summary>Falla si la serie no admite números escritos a mano («Manual Nos.»).</summary>
    Task TestManualAsync(string seriesCode, CancellationToken cancellationToken = default);

    /// <summary>
    /// Crea la serie con un tramo desde <paramref name="startingNo"/> si no existe (en la empresa actual); si existe, no la
    /// toca. Para la instalación de una extensión, que siembra sus series como «Default» de su configuración.
    /// </summary>
    Task EnsureAsync(string seriesCode, string description, string startingNo, bool manualNos = false, string? endingNo = null, CancellationToken cancellationToken = default);

    /// <summary>¿Es <paramref name="relatedSeries"/> la propia serie o una relacionada con <paramref name="defaultSeries"/>?</summary>
    Task<bool> AreRelatedAsync(string defaultSeries, string relatedSeries, CancellationToken cancellationToken = default);
}
