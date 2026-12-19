namespace DotFoundry.Tables;

/// <summary>How a FlowField (a computed field that aggregates another table) is computed.</summary>
public enum FlowMethod
{
    /// <summary>Sum of the source field over the rows that match the condition. The field has the source field's type.</summary>
    Sum,
    /// <summary>How many rows match the condition. The field is <c>int</c>.</summary>
    Count,
    /// <summary>Whether any row matches the condition. The field is <c>bool</c>.</summary>
    Exist,
    /// <summary>The source field of the first row (by primary key) that matches the condition, or null. The field is nullable.</summary>
    Lookup,
    /// <summary>Minimum of the source field, or null if there are no rows. The field is nullable.</summary>
    Min,
    /// <summary>Maximum of the source field, or null if there are no rows. The field is nullable.</summary>
    Max,
    /// <summary>Average of the source field, or null if there are no rows. The field is nullable (<c>double?</c> for integers).</summary>
    Average,
}

/// <summary>
/// FlowFilter field (a date or location filter, for example): neither stored nor shown as a column; it is a filter the
/// user sets in the list's filter pane, under "Filter totals by", and that applies to the FlowFields whose condition uses
/// it with <see cref="FlowFilters.Matches{T}(T, T)"/>. The property type is that of the values it filters
/// (<c>DateOnly?</c> for a date filter) and must be nullable.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class FlowFilterFieldAttribute : Attribute;

/// <summary>
/// Conditions of a FlowField (<see cref="ComputedField{TEntity, TValue}.Sum{TSource}"/> and the other aggregates) that
/// are not plain comparisons. They only have a meaning inside those conditions, which the framework translates to SQL;
/// called directly they throw.
/// </summary>
public static class FlowFilters
{
    /// <summary>
    /// The source field matches the filter the user put on the FlowFilter field <paramref name="flowFilter"/> ("Filter totals
    /// by"); while that field has no filter the condition filters nothing: <c>x.DateFilter.Matches(i.PostingDate)</c>.
    /// </summary>
    public static bool Matches<T>(this T flowFilter, T value)
        => throw new InvalidOperationException("Matches is only used in the condition of a FlowField.");

    /// <summary>
    /// The source field matches a filter in filter syntax, resolved when the query runs: for relative dates
    /// (<c>i.DueDate.MatchesFilter("..t-1D")</c>). Prefer typed comparisons for everything else.
    /// </summary>
    public static bool MatchesFilter<T>(this T value, string filter)
        => throw new InvalidOperationException("MatchesFilter is only used in the condition of a FlowField.");
}
