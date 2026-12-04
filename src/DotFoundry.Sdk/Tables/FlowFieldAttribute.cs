namespace DotFoundry.Tables;

/// <summary>How a calculated field is computed.</summary>
public enum FlowMethod
{
    /// <summary>Sum of the source field over the rows that match the filters. The field has the source field's type.</summary>
    Sum,
    /// <summary>How many rows match the filters. The field is <c>int</c>.</summary>
    Count,
    /// <summary>Whether any row matches the filters. The field is <c>bool</c>.</summary>
    Exist,
    /// <summary>The source field of the first row (by primary key) that matches the filters, or null. The field is nullable.</summary>
    Lookup,
    /// <summary>Minimum of the source field, or null if there are no rows. The field is nullable.</summary>
    Min,
    /// <summary>Maximum of the source field, or null if there are no rows. The field is nullable.</summary>
    Max,
    /// <summary>Average of the source field, or null if there are no rows. The field is nullable (<c>double?</c> for integers).</summary>
    Average,
}

/// <summary>
/// Calculated field (FlowField): not stored in the database; computed with a subquery over <paramref name="table"/> in
/// the same query that fetches the rows (not one query per row) and shown read-only in lists and cards. The filters go in
/// <see cref="FlowFilterAttribute"/>, one per condition. The property type must match the method: <c>int</c> for Count,
/// <c>bool</c> for Exist, the source field's type for Sum and its nullable version for Lookup, Min, Max and Average.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class FlowFieldAttribute(FlowMethod method, Type table, string? field = null) : Attribute
{
    public FlowMethod Method { get; } = method;

    /// <summary>Source table (a class that inherits from <see cref="TableEntity"/>, of this extension or of one it depends on).</summary>
    public Type Table { get; } = table;

    /// <summary>Property of the source table that is summed, looked up or compared; not used with Count or Exist.</summary>
    public string? Field { get; } = field;
}

/// <summary>
/// A condition of the calculated field: the field <paramref name="sourceField"/> of the source table must equal a field
/// of this table (<see cref="Field"/>), equal a constant (<see cref="Const"/>) or match a filter in filter syntax
/// (<see cref="Filter"/>: <c>Open|Pending</c>, <c>&lt;&gt;Closed</c>, <c>&lt;t</c>, <c>-CM..CM</c>). If
/// <see cref="Field"/> is a FlowFilter field (<see cref="FlowFilterFieldAttribute"/>), the condition is the filter the
/// user puts on it, and it filters nothing while empty. Several conditions are combined with AND.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = true)]
public sealed class FlowFilterAttribute(string sourceField) : Attribute
{
    /// <summary>Property of the source table that is filtered.</summary>
    public string SourceField { get; } = sourceField;

    /// <summary>Property of this table it is compared with (usually the key that links the two tables).</summary>
    public string? Field { get; init; }

    /// <summary>Fixed value it is compared with (a <c>bool</c>, a text, a number or the name of an enum value).</summary>
    public object? Const { get; init; }

    /// <summary>Filter in filter syntax the field must match; relative dates are resolved at query time.</summary>
    public string? Filter { get; init; }
}

/// <summary>
/// FlowFilter field (a date or location filter, for example): neither stored nor shown as a column; it is a filter the
/// user sets in the list's filter pane, under "Filter totals by", and that applies to the calculated fields that name it
/// in a <c>[FlowFilter(..., Field = nameof(...))]</c>. The property type is that of the values it filters
/// (<c>DateOnly?</c> for a date filter) and must be nullable; it carries <c>[Field]</c> like any field.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class FlowFilterFieldAttribute : Attribute;
