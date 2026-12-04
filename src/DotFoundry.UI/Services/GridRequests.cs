using System.Collections;
using BlazorBlueprint.Primitives;
using BlazorBlueprint.Primitives.DataGrid;
using BlazorBlueprint.Primitives.Filtering;
using DotFoundry.Data.Querying;

namespace DotFoundry.UI.Services;

/// <summary>
/// Converts what the Blazor Blueprint DataGrid requests (range, sort and per-column filters) into
/// <see cref="ListQuery"/>, which the platform understands. Each column's id is the entity property name and the
/// operators have the same names on both sides, so the mapping is by name.
/// </summary>
public static class GridRequests
{
    public static ListQuery ToQuery(DataGridRequest request) => new()
    {
        Skip = request.StartIndex,
        Take = request.Count,
        Sort = [.. request.SortDefinitions.Where(s => s.Direction != SortDirection.None).Select(s => new ListSort(s.ColumnId, s.Direction == SortDirection.Descending))],
        Filters = ToFilters(request.Filters),
    };

    public static IReadOnlyList<ListFilter> ToFilters(IReadOnlyDictionary<string, FilterCondition> filters)
        => [.. filters.Select(f => ToFilter(f.Key, f.Value)).Where(IsComplete)];

    public static ListFilter ToFilter(string column, FilterCondition condition)
        => condition.Value is FilterText expression
            ? ListFilter.Of(column, expression.Text)
            : new(column, Enum.Parse<ListOperator>(condition.Operator.ToString()), Plain(condition.Value), Plain(condition.ValueEnd));

    /// <summary>A half-built filter (operator without a value) does not filter, as in the library's DataGrid.</summary>
    public static bool IsComplete(ListFilter filter) => filter.Operator switch
    {
        ListOperator.IsEmpty or ListOperator.IsNotEmpty or ListOperator.IsTrue or ListOperator.IsFalse => true,
        ListOperator.In or ListOperator.NotIn => filter.Value is IEnumerable list and not string && list.Cast<object?>().Any(),
        ListOperator.Between => filter.Value is not null && filter.ValueEnd is not null,
        ListOperator.Matches => !string.IsNullOrWhiteSpace(filter.Value?.ToString()),
        _ => filter.Value is not null && filter.Value as string != string.Empty,
    };

    /// <summary>
    /// The reverse: a platform filter as a DataGrid condition, to open an already filtered list. Periods and units map
    /// back to the library's enums; an enum value goes by name (as in the options). A filter-syntax filter
    /// (<see cref="ListOperator.Matches"/>) goes whole as <see cref="FilterText"/>.
    /// </summary>
    public static FilterCondition ToCondition(ListFilter filter) => filter.Operator == ListOperator.Matches
        ? new FilterCondition { Field = filter.Property, Operator = FilterOperator.Equals, Value = new FilterText(filter.Value?.ToString() ?? string.Empty) }
        : new()
    {
        Field = filter.Property,
        Operator = Enum.Parse<FilterOperator>(filter.Operator.ToString()),
        Value = filter.Operator switch
        {
            ListOperator.DateIs or ListOperator.DateIsNot when filter.Value is string preset && Enum.TryParse<DatePreset>(preset, true, out var datePreset) => datePreset,
            ListOperator.InLast or ListOperator.InNext when filter.Value is not null => System.Convert.ToDouble(filter.Value, System.Globalization.CultureInfo.InvariantCulture),
            _ => Display(filter.Value),
        },
        ValueEnd = filter.Operator switch
        {
            ListOperator.InLast or ListOperator.InNext when filter.ValueEnd is string unit && Enum.TryParse<InLastPeriod>(unit, true, out var period) => period,
            _ => Display(filter.ValueEnd),
        },
    };

    /// <summary>
    /// A value as the DataGrid filter editor expects it: enums by name, numbers as double, dates as DateTime.
    /// </summary>
    private static object? Display(object? value) => value switch
    {
        null => null,
        Enum choice => choice.ToString(),
        DotFoundry.Tables.IExtensibleEnum choice => choice.Name,
        IEnumerable list and not string => list.Cast<object?>().Select(Display).OfType<object>().ToArray(),
        decimal or int or long or short or float => System.Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture),
        DateOnly day => day.ToDateTime(TimeOnly.MinValue),
        DateTimeOffset at => at.UtcDateTime,
        _ => value,
    };

    /// <summary>The library's enums (periods, units) travel by name; everything else as is.</summary>
    private static object? Plain(object? value) => value switch
    {
        Enum choice => choice.ToString(),
        DotFoundry.Tables.IExtensibleEnum choice => choice.Name,
        string text when text.Length == 0 => null,
        _ => value,
    };
}
