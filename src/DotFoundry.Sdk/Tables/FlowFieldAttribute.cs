namespace DotFoundry.Tables;

/// <summary>Cómo se calcula un campo calculado.</summary>
public enum FlowMethod
{
    /// <summary>Suma del campo origen en las filas que cumplen los filtros. El campo tiene el tipo del campo origen.</summary>
    Sum,
    /// <summary>Cuántas filas cumplen los filtros. El campo es <c>int</c>.</summary>
    Count,
    /// <summary>Si alguna fila cumple los filtros. El campo es <c>bool</c>.</summary>
    Exist,
    /// <summary>El campo origen de la primera fila (por clave primaria) que cumple los filtros, o null. El campo es anulable.</summary>
    Lookup,
    /// <summary>Mínimo del campo origen, o null si no hay filas. El campo es anulable.</summary>
    Min,
    /// <summary>Máximo del campo origen, o null si no hay filas. El campo es anulable.</summary>
    Max,
    /// <summary>Media del campo origen, o null si no hay filas. El campo es anulable (<c>double?</c> para enteros).</summary>
    Average,
}

/// <summary>
/// Campo calculado: no se guarda en la base de datos; se calcula con una subconsulta
/// sobre <paramref name="table"/> en la misma consulta que trae las filas (sin una consulta por fila) y se muestra de solo
/// lectura en listas y fichas. Los filtros van en <see cref="FlowFilterAttribute"/>, uno por condición. El tipo de la
/// propiedad debe corresponder al método: <c>int</c> para Count, <c>bool</c> para Exist, el tipo del campo origen para Sum
/// y su versión anulable para Lookup, Min, Max y Average.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class FlowFieldAttribute(FlowMethod method, Type table, string? field = null) : Attribute
{
    public FlowMethod Method { get; } = method;

    /// <summary>Tabla origen (una clase que hereda de <see cref="TableEntity"/>, de esta extensión o de una de la que depende).</summary>
    public Type Table { get; } = table;

    /// <summary>Propiedad de la tabla origen que se suma, se busca o se compara; no se usa con Count ni Exist.</summary>
    public string? Field { get; } = field;
}

/// <summary>
/// Una condición del campo calculado: el campo
/// <paramref name="sourceField"/> de la tabla origen debe ser igual a un campo de esta tabla (<see cref="Field"/>),
/// igual a una constante (<see cref="Const"/>) o cumplir un filtro con la sintaxis
/// de filtros (<see cref="Filter"/>: <c>Open|Pending</c>, <c>&lt;&gt;Closed</c>, <c>&lt;t</c>,
/// <c>-CM..CM</c>). Si <see cref="Field"/> es un campo FlowFilter (<see cref="FlowFilterFieldAttribute"/>), la condición es el
/// filtro que el usuario ponga en él y no filtra nada mientras esté vacío. Varias condiciones se combinan con Y.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = true)]
public sealed class FlowFilterAttribute(string sourceField) : Attribute
{
    /// <summary>Propiedad de la tabla origen que se filtra.</summary>
    public string SourceField { get; } = sourceField;

    /// <summary>Propiedad de esta tabla con la que se compara (la clave que enlaza las dos tablas, normalmente).</summary>
    public string? Field { get; init; }

    /// <summary>Valor fijo con el que se compara (un <c>bool</c>, un texto, un número o el nombre de un valor enumerado).</summary>
    public object? Const { get; init; }

    /// <summary>Filtro con la sintaxis de filtros que debe cumplir el campo; las fechas relativas se resuelven al consultar.</summary>
    public string? Filter { get; init; }
}

/// <summary>
/// Campo FlowFilter (un filtro de fechas o de almacén, por ejemplo): no se guarda ni se muestra como columna;
/// es un filtro que el usuario pone en el panel de filtros de la lista, bajo «Filter totals by», y que se aplica a los campos
/// calculados que lo nombran en un <c>[FlowFilter(..., Field = nameof(...))]</c>. El tipo de la propiedad es el de los valores
/// que filtra (<c>DateOnly?</c> para un filtro de fechas) y debe ser anulable; lleva <c>[Field]</c> como cualquier campo.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class FlowFilterFieldAttribute : Attribute;
