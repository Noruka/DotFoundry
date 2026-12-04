using DotFoundry.Metadata;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Data.Querying;

/// <summary>
/// Lo que necesitan los campos calculados para resolverse en una consulta: la hora, para las fechas relativas de sus
/// filtros (<c>[FlowFilter(..., Filter = "&lt;t")]</c>), y el valor de los campos FlowFilter de la tabla
/// (<c>[FlowFilterField]</c>, «Filter totals by» del panel de filtros), por su <see cref="FieldMetadata.Key"/>.
/// </summary>
public sealed record FlowScope(DateTimeOffset Now, IReadOnlyDictionary<string, string>? Filters = null)
{
    /// <summary>El filtro puesto en un campo FlowFilter, o null si no tiene.</summary>
    public string? FilterOf(FieldMetadata field)
        => Filters is not null && Filters.TryGetValue(field.Key, out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;

    /// <summary>
    /// El ámbito de una consulta: los filtros de la lista sobre campos FlowFilter pasan a ser sus valores (un filtro con la
    /// sintaxis de filtros, o igualdad si la lista lo trae como valor simple).
    /// </summary>
    public static FlowScope From(TableMetadata table, IEnumerable<ListFilter> filters, DateTimeOffset now)
    {
        Dictionary<string, string>? values = null;
        foreach (var filter in filters)
        {
            if (table.FindField(filter.Property) is not { IsFlowFilter: true } field)
                continue;
            if (Text(filter) is { } text)
                (values ??= new(StringComparer.Ordinal))[field.Key] = text;
        }
        return new FlowScope(now, values);
    }

    /// <summary>El texto con la sintaxis de filtros de un filtro simple (lo que deja el editor de la cabecera de una columna).</summary>
    private static string? Text(ListFilter filter)
    {
        static string V(object? value) => value switch
        {
            null => string.Empty,
            DateOnly day => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            DateTime at => at.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            DateTimeOffset at => at.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
            _ => Quote(value.ToString()!),
        };
        return filter.Operator switch
        {
            ListOperator.Matches => filter.Value?.ToString(),
            ListOperator.Equals => V(filter.Value),
            ListOperator.NotEquals => "<>" + V(filter.Value),
            ListOperator.GreaterThan => ">" + V(filter.Value),
            ListOperator.GreaterOrEqual => V(filter.Value) + "..",
            ListOperator.LessThan => "<" + V(filter.Value),
            ListOperator.LessOrEqual => ".." + V(filter.Value),
            ListOperator.Between => $"{V(filter.Value)}..{V(filter.ValueEnd)}",
            ListOperator.IsEmpty => "''",
            ListOperator.IsNotEmpty => "<>''",
            ListOperator.IsTrue => "Yes",
            ListOperator.IsFalse => "No",
            ListOperator.In when filter.Value is System.Collections.IEnumerable list and not string => string.Join("|", list.Cast<object?>().Select(V)),
            _ => throw new ListQueryException(T("A FlowFilter field cannot be filtered with '{0}'; use the filter syntax.", filter.Operator)),
        };
    }

    /// <summary>Un valor con caracteres de la sintaxis entre comillas simples.</summary>
    private static string Quote(string value)
        => value.IndexOfAny(['|', '&', '(', ')', '.', '<', '>', '=', '*', '?', '@', '\'']) >= 0 ? "'" + value.Replace("'", "''") + "'" : value;
}
