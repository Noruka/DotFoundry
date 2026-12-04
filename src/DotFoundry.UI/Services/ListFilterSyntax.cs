using System.Globalization;
using BlazorBlueprint.Primitives.Filtering;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.UI.Services;

/// <summary>
/// La sintaxis de filtros en el panel de filtros de una lista y en la dirección: un texto por campo
/// que analiza <see cref="FilterExpression"/> (<c>a|b</c>, <c>a&amp;b</c>, paréntesis, <c>a..b</c>, <c>&lt;&gt;a</c>,
/// <c>&lt;a</c>, <c>''</c>, comodines <c>*</c> y <c>?</c>, <c>t</c> y fórmulas de fecha como <c>-CM..CM</c>). Lo que cabe
/// en un filtro de columna del DataGrid (un valor, un rango, una lista de valores, un prefijo) se traduce a ese filtro, para
/// que la cabecera de la columna lo muestre; el resto, y todo lo que lleva fechas relativas (que se resuelven en cada
/// consulta), viaja como <see cref="ListOperator.Matches"/> con el texto tal cual.
/// </summary>
public static class ListFilterSyntax
{
    /// <summary>Traduce el texto; con texto vacío devuelve null (sin filtro). Un texto que no se entiende deja <paramref name="error"/>.</summary>
    public static ListFilter? Parse(FieldMetadata field, string? text, out string? error)
    {
        error = null;
        var raw = text?.Trim() ?? string.Empty;
        if (raw.Length == 0) return null;
        FilterNode? node;
        bool relative;
        try
        {
            node = FilterExpression.Parse(raw, field.ClrType, field.Enum, DateTimeOffset.UtcNow, out relative);
        }
        catch (FilterSyntaxException e)
        {
            error = e.Message;
            return null;
        }
        if (node is null) return null;
        if (!relative && !field.IsFlowFilter && Simple(field, node) is { } simple) return simple;
        return ListFilter.Of(field.Key, raw);
    }

    /// <summary>El filtro de columna equivalente a una expresión sencilla, o null si no lo hay.</summary>
    private static ListFilter? Simple(FieldMetadata field, FilterNode node)
    {
        var key = field.Key;
        var isBool = FieldDisplay.Underlying(field) == typeof(bool);
        switch (node)
        {
            case FilterTerm { Comparison: FilterComparison.Equal, Value: bool yes } when isBool:
                return new(key, yes ? ListOperator.IsTrue : ListOperator.IsFalse);
            case FilterTerm { Comparison: FilterComparison.NotEqual, Value: bool yes } when isBool:
                return new(key, yes ? ListOperator.IsFalse : ListOperator.IsTrue);
            case FilterTerm { Comparison: FilterComparison.Like, Value: string pattern }:
            {
                // Solo a*, *a y *a* sin más comodines ni escapes caben en un filtro de columna.
                var starts = pattern.StartsWith('*');
                var ends = pattern.Length > 1 && pattern.EndsWith('*') && pattern[^2] != '\\';
                var inner = pattern[(starts ? 1 : 0)..(pattern.Length - (ends ? 1 : 0))];
                if (inner.Length == 0 || inner.IndexOfAny(['*', '?', '\\']) >= 0) return null;
                return new(key, starts && ends ? ListOperator.Contains : starts ? ListOperator.EndsWith : ListOperator.StartsWith, inner);
            }
            case FilterTerm term:
                return term.Comparison switch
                {
                    FilterComparison.Equal => new(key, ListOperator.Equals, term.Value),
                    FilterComparison.NotEqual => new(key, ListOperator.NotEquals, term.Value),
                    FilterComparison.Less => new(key, ListOperator.LessThan, term.Value),
                    FilterComparison.LessOrEqual => new(key, ListOperator.LessOrEqual, term.Value),
                    FilterComparison.Greater => new(key, ListOperator.GreaterThan, term.Value),
                    FilterComparison.GreaterOrEqual => new(key, ListOperator.GreaterOrEqual, term.Value),
                    FilterComparison.Range => new(key, ListOperator.Between, term.Value, term.ValueEnd),
                    FilterComparison.Empty => new(key, ListOperator.IsEmpty),
                    FilterComparison.NotEmpty => new(key, ListOperator.IsNotEmpty),
                    _ => null,
                };
            case FilterAny any when !isBool && any.Items.All(i => i is FilterTerm { Comparison: FilterComparison.Equal }):
                return new(key, ListOperator.In, any.Items.Cast<FilterTerm>().Select(t => t.Value!).ToArray());
            default:
                return null;
        }
    }

    /// <summary>Si dos filtros piden lo mismo (mismo operador y mismos valores, comparados como texto invariante).</summary>
    public static bool Same(ListFilter a, ListFilter b)
        => a.Operator == b.Operator && Equals(Plain(a.Value), Plain(b.Value)) && Equals(Plain(a.ValueEnd), Plain(b.ValueEnd));

    /// <summary>Si el filtro puesto en la columna es el que da <paramref name="text"/> (para marcar la vista activa).</summary>
    public static bool Matches(FieldMetadata field, FilterCondition? condition, string text)
        => condition is not null && Parse(field, text, out _) is { } expected && Same(GridRequests.ToFilter(field.Key, condition), expected);

    private static object? Plain(object? value) => value switch
    {
        null => null,
        Enum e => e.ToString(),
        DotFoundry.Tables.IExtensibleEnum e => e.Name,
        System.Collections.IEnumerable list and not string => string.Join("|", list.Cast<object?>().Select(Plain)),
        DateOnly day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTime at when at.TimeOfDay == TimeSpan.Zero => DateOnly.FromDateTime(at).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    /// <summary>El texto que describe un filtro puesto en la columna, con la misma sintaxis cuando es posible.</summary>
    public static string Format(FieldMetadata field, FilterCondition? condition)
    {
        if (condition is null) return string.Empty;
        if (condition.Value is FilterText expression) return expression.Text;
        var value = Text(field, condition.Value);
        var end = Text(field, condition.ValueEnd);
        return condition.Operator switch
        {
            FilterOperator.Equals => value,
            FilterOperator.NotEquals => "<>" + value,
            FilterOperator.IsEmpty => "''",
            FilterOperator.IsNotEmpty => "<>''",
            FilterOperator.Contains => $"*{value}*",
            FilterOperator.StartsWith => $"{value}*",
            FilterOperator.EndsWith => $"*{value}",
            FilterOperator.GreaterThan => ">" + value,
            FilterOperator.GreaterOrEqual => value + "..",
            FilterOperator.LessThan => "<" + value,
            FilterOperator.LessOrEqual => ".." + value,
            FilterOperator.Between => $"{value}..{end}",
            // Sí/No en el idioma del usuario (FilterExpression los entiende también en español); en la dirección, bajo
            // Translations.Neutral(), salen en inglés.
            FilterOperator.IsTrue => T("Yes"),
            FilterOperator.IsFalse => T("No"),
            FilterOperator.In when condition.Value is System.Collections.IEnumerable list and not string => string.Join("|", list.Cast<object?>().Select(v => Text(field, v))),
            // El nombre del operador en palabras («Not Contains»), traducido: las claves están a mano en ui-core.es.json.
            _ => $"{Of(FieldDisplay.Caption(condition.Operator.ToString()))} {value} {end}".Trim(),
        };
    }

    private static string Text(FieldMetadata field, object? value)
    {
        var type = FieldDisplay.Underlying(field);
        return value switch
        {
            null => string.Empty,
            string name when type.IsEnum => FieldDisplay.MemberCaption(type, name),
            string name when field.Enum is { IsExtensible: true } values => values.Parse(name) is { } chosen ? values.CaptionOf(chosen) : name,
            double number => number.ToString(CultureInfo.CurrentCulture),
            DateTime at when type == typeof(DateOnly) => DateOnly.FromDateTime(at).ToString("d", CultureInfo.CurrentCulture),
            DateTime at => at.ToString("g", CultureInfo.CurrentCulture),
            _ => FieldDisplay.Text(value),
        };
    }
}

/// <summary>
/// Un filtro con la sintaxis de filtros guardado en el estado del DataGrid (que solo conoce sus operadores): va
/// como valor de la condición y <see cref="GridRequests"/> lo devuelve como <see cref="ListOperator.Matches"/>.
/// </summary>
public sealed record FilterText(string Text)
{
    public override string ToString() => Text;
}
