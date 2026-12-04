namespace DotFoundry.Data.Querying;

/// <summary>
/// Operadores de filtro de una columna de lista. Son los mismos nombres que usa el DataGrid de Blazor Blueprint, de modo que
/// la UI los traduce por nombre, pero este tipo no depende de la librería: lo mismo servirá para OData o para una API.
/// </summary>
public enum ListOperator
{
    Equals,
    NotEquals,
    IsEmpty,
    IsNotEmpty,
    Contains,
    NotContains,
    StartsWith,
    EndsWith,
    GreaterThan,
    LessThan,
    GreaterOrEqual,
    LessOrEqual,
    Between,
    InLast,
    InNext,
    In,
    NotIn,
    IsTrue,
    IsFalse,
    DateIs,
    DateIsNot,
    /// <summary>Texto con comodines: <c>*</c> cualquier texto, <c>?</c> un carácter (<c>\*</c> y <c>\?</c>, literales).</summary>
    Like,
    /// <summary>
    /// Un filtro con la sintaxis de filtros en <see cref="ListFilter.Value"/> (<c>Open|Pending</c>, <c>&lt;t</c>,
    /// <c>1000..5000&amp;&lt;&gt;2500</c>), que se analiza con <see cref="DotFoundry.Metadata.FilterExpression"/> cada vez que se consulta.
    /// </summary>
    Matches,
    /// <summary>
    /// El buscador de una lista (03/12/2026): el texto de <see cref="ListFilter.Value"/> en cualquiera de los campos de
    /// <see cref="ListFilter.ValueEnd"/> (sus claves separadas por comas), con O. Va con los demás filtros, así que contar,
    /// borrar «todas las que coinciden», las acciones y la exportación ven lo mismo que la lista. Ver <see cref="ListFilter.Search"/>.
    /// </summary>
    Search,
}

/// <summary>Orden por un campo (nombre de la propiedad de la entidad).</summary>
public sealed record ListSort(string Property, bool Descending = false);

/// <summary>
/// Filtro sobre un campo (nombre de la propiedad). <see cref="Value"/> admite el tipo del campo o su texto; para
/// <see cref="ListOperator.Between"/> el final va en <see cref="ValueEnd"/>; para <see cref="ListOperator.In"/> y
/// <see cref="ListOperator.NotIn"/>, <see cref="Value"/> es una colección; para <see cref="ListOperator.InLast"/> e
/// <see cref="ListOperator.InNext"/>, la cantidad en <see cref="Value"/> y la unidad (Days, Weeks, Months, Hours, Minutes,
/// Seconds) en <see cref="ValueEnd"/>; para <see cref="ListOperator.DateIs"/>, el periodo (Today, ThisWeek, LastMonth…);
/// para <see cref="ListOperator.Matches"/>, el texto del filtro con la sintaxis de filtros.
/// </summary>
public sealed record ListFilter(string Property, ListOperator Operator, object? Value = null, object? ValueEnd = null)
{
    /// <summary>Un filtro con la sintaxis de filtros sobre el campo (<c>ListFilter.Of("Status", "Open|Pending")</c>).</summary>
    public static ListFilter Of(string property, string filter) => new(property, ListOperator.Matches, filter);

    /// <summary>La propiedad de un filtro <see cref="ListOperator.Search"/>: no es la de ningún campo.</summary>
    public const string SearchProperty = "*";

    /// <summary>
    /// El buscador: <paramref name="text"/> en cualquiera de <paramref name="fields"/> (claves de campo). El texto se busca
    /// como «contiene» en los de texto; en números, fechas, sí/no y enumerados, solo si se entiende como un valor de ese tipo
    /// (un enumerado, por su caption en el idioma del usuario).
    /// </summary>
    public static ListFilter Search(IEnumerable<string> fields, string text) => new(SearchProperty, ListOperator.Search, text.Trim(), string.Join(",", fields));

    /// <summary>Si es el filtro del buscador (<see cref="Search"/>).</summary>
    public bool IsSearch => Operator == ListOperator.Search;
}

/// <summary>Lo que pide una lista: filtros por campo, orden y el tramo de filas.</summary>
public sealed record ListQuery
{
    public IReadOnlyList<ListFilter> Filters { get; init; } = [];
    public IReadOnlyList<ListSort> Sort { get; init; } = [];
    public int Skip { get; init; }
    public int? Take { get; init; }

    /// <summary>Texto de búsqueda libre: «contiene» en cualquiera de los campos de <see cref="SearchIn"/> (el buscador de un lookup).</summary>
    public string? Search { get; init; }

    /// <summary>Campos de texto (nombres de propiedad) en los que busca <see cref="Search"/>.</summary>
    public IReadOnlyList<string> SearchIn { get; init; } = [];

    /// <summary>
    /// Una condición más, ya como expresión sobre la fila (el <c>$filter</c> de OData, con O, Y y NO anidados), que se añade a
    /// los filtros. Los campos se leen con <see cref="TableQuery.ValueOf"/> para que los calculados y los de extensión valgan.
    /// </summary>
    public ListCondition? Condition { get; init; }

    public static ListQuery All { get; } = new();

    public bool HasFilters => Filters.Count > 0;
}

/// <summary>Construye el cuerpo de una condición sobre <paramref name="entity"/>; <paramref name="sources"/> da las raíces de otras tablas.</summary>
public delegate System.Linq.Expressions.Expression ListCondition(System.Linq.Expressions.ParameterExpression entity, Func<DotFoundry.Metadata.TableMetadata, IQueryable>? sources);

/// <summary>Un filtro que no se puede aplicar al campo (operador que no le corresponde o valor que no se puede leer).</summary>
public sealed class ListQueryException(string message) : Exception(message);
