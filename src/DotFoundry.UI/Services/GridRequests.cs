using System.Collections;
using BlazorBlueprint.Primitives;
using BlazorBlueprint.Primitives.DataGrid;
using BlazorBlueprint.Primitives.Filtering;
using DotFoundry.Data.Querying;

namespace DotFoundry.UI.Services;

/// <summary>
/// Paso de lo que pide el DataGrid de Blazor Blueprint (tramo, orden y filtros por columna) a <see cref="ListQuery"/>, lo
/// que entiende la plataforma. El id de cada columna es el nombre de la propiedad de la entidad y los operadores se llaman
/// igual en ambos lados, así que la traducción es por nombre.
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

    /// <summary>Un filtro a medias (operador sin valor) no filtra, igual que en el DataGrid de la librería.</summary>
    public static bool IsComplete(ListFilter filter) => filter.Operator switch
    {
        ListOperator.IsEmpty or ListOperator.IsNotEmpty or ListOperator.IsTrue or ListOperator.IsFalse => true,
        ListOperator.In or ListOperator.NotIn => filter.Value is IEnumerable list and not string && list.Cast<object?>().Any(),
        ListOperator.Between => filter.Value is not null && filter.ValueEnd is not null,
        ListOperator.Matches => !string.IsNullOrWhiteSpace(filter.Value?.ToString()),
        _ => filter.Value is not null && filter.Value as string != string.Empty,
    };

    /// <summary>
    /// El paso contrario: un filtro de la plataforma como condición del DataGrid, para abrir una lista ya filtrada. Los
    /// periodos y unidades vuelven a los enumerados de la librería; un valor enumerado va por su nombre (como en las opciones).
    /// Un filtro con la sintaxis de filtros (<see cref="ListOperator.Matches"/>) va entero como <see cref="FilterText"/>.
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

    /// <summary>Un valor como lo espera el editor de filtros del DataGrid: enumerados por nombre, números como double, fechas como DateTime.</summary>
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

    /// <summary>Los enumerados de la librería (periodos, unidades) viajan por su nombre; lo demás, tal cual.</summary>
    private static object? Plain(object? value) => value switch
    {
        Enum choice => choice.ToString(),
        DotFoundry.Tables.IExtensibleEnum choice => choice.Name,
        string text when text.Length == 0 => null,
        _ => value,
    };
}
