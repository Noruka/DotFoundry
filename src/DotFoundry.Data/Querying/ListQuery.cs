namespace DotFoundry.Data.Querying;

/// <summary>
/// Filter operators of a list column. They use the same names as the Blazor Blueprint DataGrid, so
/// the UI maps them by name, but this type does not depend on the library: it works the same for OData or an API.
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
    /// <summary>Text with wildcards: <c>*</c> any text, <c>?</c> one character (<c>\*</c> and <c>\?</c> are literals).</summary>
    Like,
    /// <summary>
    /// A filter in filter syntax in <see cref="ListFilter.Value"/> (<c>Open|Pending</c>, <c>&lt;t</c>,
    /// <c>1000..5000&amp;&lt;&gt;2500</c>), parsed with <see cref="DotFoundry.Metadata.FilterExpression"/> on every query.
    /// </summary>
    Matches,
    /// <summary>
    /// A list search box: the text in <see cref="ListFilter.Value"/> in any of the fields in
    /// <see cref="ListFilter.ValueEnd"/> (their keys, comma-separated), combined with OR. It goes with the other filters, so counting,
    /// deleting "all matching", actions and export see the same as the list. See <see cref="ListFilter.Search"/>.
    /// </summary>
    Search,
}

/// <summary>Sort by a field (entity property name).</summary>
public sealed record ListSort(string Property, bool Descending = false);

/// <summary>
/// Filter on a field (property name). <see cref="Value"/> accepts the field type or its text; for
/// <see cref="ListOperator.Between"/> the end goes in <see cref="ValueEnd"/>; for <see cref="ListOperator.In"/> and
/// <see cref="ListOperator.NotIn"/>, <see cref="Value"/> is a collection; for <see cref="ListOperator.InLast"/> and
/// <see cref="ListOperator.InNext"/>, the amount in <see cref="Value"/> and the unit (Days, Weeks, Months, Hours, Minutes,
/// Seconds) in <see cref="ValueEnd"/>; for <see cref="ListOperator.DateIs"/>, the period (Today, ThisWeek, LastMonth…);
/// for <see cref="ListOperator.Matches"/>, the filter text in filter syntax.
/// </summary>
public sealed record ListFilter(string Property, ListOperator Operator, object? Value = null, object? ValueEnd = null)
{
    /// <summary>A filter-syntax filter on the field (<c>ListFilter.Of("Status", "Open|Pending")</c>).</summary>
    public static ListFilter Of(string property, string filter) => new(property, ListOperator.Matches, filter);

    /// <summary>The property of a <see cref="ListOperator.Search"/> filter: it is not any field's.</summary>
    public const string SearchProperty = "*";

    /// <summary>
    /// The search box: <paramref name="text"/> in any of <paramref name="fields"/> (field keys). The text is matched
    /// as "contains" in text fields; in numbers, dates, yes/no and enums, only if it parses as a value of that type
    /// (an enum, by its caption in the user's language).
    /// </summary>
    public static ListFilter Search(IEnumerable<string> fields, string text) => new(SearchProperty, ListOperator.Search, text.Trim(), string.Join(",", fields));

    /// <summary>Whether it is the search box filter (<see cref="Search"/>).</summary>
    public bool IsSearch => Operator == ListOperator.Search;
}

/// <summary>What a list requests: field filters, sort order and the row range.</summary>
public sealed record ListQuery
{
    public IReadOnlyList<ListFilter> Filters { get; init; } = [];
    public IReadOnlyList<ListSort> Sort { get; init; } = [];
    public int Skip { get; init; }
    public int? Take { get; init; }

    /// <summary>Free search text: "contains" in any of the fields in <see cref="SearchIn"/> (a lookup's search box).</summary>
    public string? Search { get; init; }

    /// <summary>Text fields (property names) <see cref="Search"/> searches in.</summary>
    public IReadOnlyList<string> SearchIn { get; init; } = [];

    /// <summary>
    /// One more condition, already as an expression over the row (OData <c>$filter</c>, with nested OR, AND and NOT), added to
    /// the filters. Fields are read with <see cref="TableQuery.ValueOf"/> so calculated and extension fields work.
    /// </summary>
    public ListCondition? Condition { get; init; }

    public static ListQuery All { get; } = new();

    public bool HasFilters => Filters.Count > 0;
}

/// <summary>Builds the body of a condition over <paramref name="entity"/>; <paramref name="sources"/> provides the roots of other tables.</summary>
public delegate System.Linq.Expressions.Expression ListCondition(System.Linq.Expressions.ParameterExpression entity, Func<DotFoundry.Metadata.TableMetadata, IQueryable>? sources);

/// <summary>A filter that cannot be applied to the field (an operator that does not fit it or a value that cannot be parsed).</summary>
public sealed class ListQueryException(string message) : Exception(message);
