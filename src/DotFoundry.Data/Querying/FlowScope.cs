using DotFoundry.Metadata;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Data.Querying;

/// <summary>
/// What calculated fields need to resolve in a query: the time, for the relative dates in their
/// filters (<c>[FlowFilter(..., Filter = "&lt;t")]</c>), and the value of the table's FlowFilter fields
/// (<c>[FlowFilterField]</c>, "Filter totals by" in the filter pane), by their <see cref="FieldMetadata.Key"/>.
/// </summary>
public sealed record FlowScope(DateTimeOffset Now, IReadOnlyDictionary<string, string>? Filters = null)
{
    /// <summary>The filter set on a FlowFilter field, or null if it has none.</summary>
    public string? FilterOf(FieldMetadata field)
        => Filters is not null && Filters.TryGetValue(field.Key, out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;

    /// <summary>
    /// The scope of a query: list filters on FlowFilter fields become their values (a filter in filter
    /// syntax, or equality if the list passes it as a simple value).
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

    /// <summary>A simple filter as filter-syntax text (what a column header editor leaves).</summary>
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

    /// <summary>A value with filter-syntax characters, in single quotes.</summary>
    private static string Quote(string value)
        => value.IndexOfAny(['|', '&', '(', ')', '.', '<', '>', '=', '*', '?', '@', '\'']) >= 0 ? "'" + value.Replace("'", "''") + "'" : value;
}
