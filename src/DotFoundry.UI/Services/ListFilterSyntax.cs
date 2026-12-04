using System.Globalization;
using BlazorBlueprint.Primitives.Filtering;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.UI.Services;

/// <summary>
/// The filter syntax in a list's filter pane and in the address: one text per field parsed by
/// <see cref="FilterExpression"/> (<c>a|b</c>, <c>a&amp;b</c>, parentheses, <c>a..b</c>, <c>&lt;&gt;a</c>,
/// <c>&lt;a</c>, <c>''</c>, wildcards <c>*</c> and <c>?</c>, <c>t</c> and date formulas like <c>-CM..CM</c>). What
/// fits in a DataGrid column filter (a value, a range, a list of values, a prefix) is converted to that filter so the
/// column header shows it; the rest, and anything with relative dates (resolved on every query), travels as
/// <see cref="ListOperator.Matches"/> with the text as is.
/// </summary>
public static class ListFilterSyntax
{
    /// <summary>
    /// Parses the text; empty text returns null (no filter). Text that cannot be parsed sets <paramref
    /// name="error"/>.
    /// </summary>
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

    /// <summary>The column filter equivalent to a simple expression, or null if there is none.</summary>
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
                // Only a*, *a and *a* without other wildcards or escapes fit in a column filter.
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

    /// <summary>
    /// Whether two filters ask for the same thing (same operator and values, compared as invariant text).
    /// </summary>
    public static bool Same(ListFilter a, ListFilter b)
        => a.Operator == b.Operator && Equals(Plain(a.Value), Plain(b.Value)) && Equals(Plain(a.ValueEnd), Plain(b.ValueEnd));

    /// <summary>
    /// Whether the column's filter is the one <paramref name="text"/> produces (to mark the active view).
    /// </summary>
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

    /// <summary>The text describing a column filter, in the same syntax when possible.</summary>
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
            // Yes/No in the user's language (FilterExpression also understands them in Spanish); in the address, under
            // Translations.Neutral(), they come out in English.
            FilterOperator.IsTrue => T("Yes"),
            FilterOperator.IsFalse => T("No"),
            FilterOperator.In when condition.Value is System.Collections.IEnumerable list and not string => string.Join("|", list.Cast<object?>().Select(v => Text(field, v))),
            // The operator name in words ("Not Contains"), translated: the keys are maintained by hand in
            // ui-core.es.json.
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
/// A filter-syntax filter stored in the DataGrid state (which only knows its own operators): it travels as the
/// condition's value and <see cref="GridRequests"/> returns it as <see cref="ListOperator.Matches"/>.
/// </summary>
public sealed record FilterText(string Text)
{
    public override string ToString() => Text;
}
