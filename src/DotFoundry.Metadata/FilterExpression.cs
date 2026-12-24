using System.Globalization;
using System.Reflection;
using System.Text;
using DotFoundry.Globalization;
using System.Text.RegularExpressions;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>A parsed filter expression: conditions combined with OR (<c>|</c>), AND (<c>&amp;</c>) and negation.</summary>
public abstract record FilterNode;

/// <summary>Holds if any of the parts holds (<c>a|b</c>).</summary>
public sealed record FilterAny(IReadOnlyList<FilterNode> Items) : FilterNode;

/// <summary>Holds if all parts hold (<c>a&amp;b</c>).</summary>
public sealed record FilterAll(IReadOnlyList<FilterNode> Items) : FilterNode;

/// <summary>The opposite of the part (<c>&lt;&gt;a*</c>).</summary>
public sealed record FilterNot(FilterNode Item) : FilterNode;

/// <summary>
/// A condition on the field value. <see cref="Value"/> is in the field type (<c>decimal</c> for numbers,
/// <see cref="DateOnly"/> or <see cref="DateTimeOffset"/> for dates, the member name for an enum);
/// <see cref="ValueEnd"/> is the end of a <see cref="FilterComparison.Range"/>; in <see cref="FilterComparison.Like"/> the
/// value is the pattern with <c>*</c> (any text) and <c>?</c> (one character).
/// </summary>
public sealed record FilterTerm(FilterComparison Comparison, object? Value = null, object? ValueEnd = null) : FilterNode;

public enum FilterComparison
{
    Equal,
    NotEqual,
    Less,
    LessOrEqual,
    Greater,
    GreaterOrEqual,
    Range,
    Empty,
    NotEmpty,
    Like,
}

/// <summary>A filter text that cannot be parsed; the message says what is wrong and is shown to the user as is.</summary>
public sealed class FilterSyntaxException(string message) : Exception(message);

/// <summary>
/// The filter syntax, the same in the filter pane, in a list URL, in a
/// <c>MatchesFilter(…)</c> in a FlowField and in widgets: <c>a|b</c> (or), <c>a&amp;b</c> (and), parentheses, <c>a..b</c>, <c>a..</c>,
/// <c>..b</c>, <c>&lt;&gt;a</c>, <c>&lt;a</c>, <c>&lt;=a</c>, <c>&gt;a</c>, <c>&gt;=a</c>, <c>''</c> (empty), <c>&lt;&gt;''</c>,
/// wildcards <c>*</c> and <c>?</c> in text, <c>@a</c> (case-insensitive, as always here) and single quotes for
/// a value with syntax characters (<c>'A|B'</c>; <c>''</c> inside is one quote). For dates, besides a written
/// date: <c>t</c>/<c>today</c> and <c>w</c>/<c>workdate</c> (today) and date formulas, alone or after
/// today: <c>-7D</c>, <c>t+1M</c>, <c>-CM</c> (start of month), <c>CM</c> (end of month), <c>CW</c>, <c>CQ</c>, <c>CY</c>,
/// <c>CM+1D</c>. In text, <c>%me</c> is the code of the querying user (<see cref="ForUser"/>), for
/// <c>[UserCode]</c> fields. A filter with relative dates or <c>%me</c> is resolved again on every query.
/// </summary>
public static partial class FilterExpression
{
    private static readonly AsyncLocal<string?> CurrentUserCode = new();

    /// <summary>The user code <c>%me</c> stands for in the current query (null: nobody, and <c>%me</c> matches nothing).</summary>
    public static string? UserCode => CurrentUserCode.Value;

    /// <summary>Sets the <c>%me</c> user code for what runs inside (a service query); disposing restores the previous one.</summary>
    public static IDisposable ForUser(string? userCode)
    {
        var previous = CurrentUserCode.Value;
        CurrentUserCode.Value = userCode;
        return new Restore(() => CurrentUserCode.Value = previous);
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

    /// <summary>The value of <c>%me</c>: the user code or, with no user, a text no code can have.</summary>
    private const string Nobody = " %me";

    /// <summary>Parses <paramref name="text"/> for a field of type <paramref name="type"/>; empty text returns null (no filter).</summary>
    public static FilterNode? Parse(string? text, Type type, DateTimeOffset now) => Parse(text, type, now, out _);

    /// <summary>Like <see cref="Parse(string?, Type, DateTimeOffset)"/>; <paramref name="relative"/> tells whether it uses today or a date formula.</summary>
    public static FilterNode? Parse(string? text, Type type, DateTimeOffset now, out bool relative) => Parse(text, type, null, now, out relative);

    /// <summary>
    /// Like <see cref="Parse(string?, Type, DateTimeOffset)"/> with the enum values in the environment
    /// (<see cref="FieldMetadata.Enum"/>): an <see cref="ExtensibleEnum{T}"/> accepts the values extensions add.
    /// </summary>
    public static FilterNode? Parse(string? text, Type type, EnumMetadata? values, DateTimeOffset now) => Parse(text, type, values, now, out _);

    public static FilterNode? Parse(string? text, Type type, EnumMetadata? values, DateTimeOffset now, out bool relative)
    {
        relative = false;
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var parser = new Parser(text, Nullable.GetUnderlyingType(type) ?? type, values, DateOnly.FromDateTime(now.UtcDateTime));
        var node = parser.Run();
        relative = parser.Relative;
        return node;
    }

    /// <summary>The text's error for a field of that type, or null if it parses (used by the metadata compiler).</summary>
    public static string? Validate(string? text, Type type, EnumMetadata? values = null)
    {
        try
        {
            Parse(text, type, values, DateTimeOffset.UtcNow);
            return null;
        }
        catch (FilterSyntaxException e)
        {
            return e.Message;
        }
    }

    /// <summary>
    /// A date formula applied to <paramref name="from"/>: <c>1D</c>, <c>-2W</c>, <c>1M</c>, <c>1Q</c>,
    /// <c>1Y</c>, and <c>C</c> + unit for the end of the current period (or its start with <c>-</c>). Weeks start on Monday.
    /// </summary>
    public static DateOnly CalcDate(string formula, DateOnly from)
    {
        var day = from;
        var rest = formula.Replace(" ", string.Empty);
        if (rest.Length == 0)
            return day;
        var matches = FormulaTerm().Matches(rest);
        if (matches.Sum(m => m.Length) != rest.Length)
            throw new FilterSyntaxException(Translations.T("'{0}' is not a date formula (use 1D, -1W, 1M, CM, -CY…).", formula));
        foreach (Match term in matches)
        {
            var negative = term.Groups["sign"].Value == "-";
            var unit = char.ToUpperInvariant(term.Groups["unit"].Value[0]);
            if (term.Groups["amount"].Value.Equals("C", StringComparison.OrdinalIgnoreCase))
            {
                day = negative ? StartOf(day, unit) : EndOf(day, unit);
                continue;
            }
            var amount = int.Parse(term.Groups["amount"].Value, CultureInfo.InvariantCulture) * (negative ? -1 : 1);
            day = unit switch
            {
                'D' => day.AddDays(amount),
                'W' => day.AddDays(7 * amount),
                'M' => day.AddMonths(amount),
                'Q' => day.AddMonths(3 * amount),
                _ => day.AddYears(amount),
            };
        }
        return day;
    }

    private static DateOnly StartOf(DateOnly day, char unit) => unit switch
    {
        'D' => day,
        'W' => day.AddDays(-(((int)day.DayOfWeek + 6) % 7)),
        'M' => new DateOnly(day.Year, day.Month, 1),
        'Q' => new DateOnly(day.Year, (day.Month - 1) / 3 * 3 + 1, 1),
        _ => new DateOnly(day.Year, 1, 1),
    };

    private static DateOnly EndOf(DateOnly day, char unit) => unit switch
    {
        'D' => day,
        'W' => StartOf(day, 'W').AddDays(6),
        'M' => StartOf(day, 'M').AddMonths(1).AddDays(-1),
        'Q' => StartOf(day, 'Q').AddMonths(3).AddDays(-1),
        _ => new DateOnly(day.Year, 12, 31),
    };

    [GeneratedRegex(@"(?<sign>[+-]?)(?<amount>\d+|[cC])(?<unit>[dDwWmMqQyY])", RegexOptions.CultureInvariant)]
    private static partial Regex FormulaTerm();

    [GeneratedRegex(@"^(?<base>today|workdate|t|w)?(?<formula>([+-]?(\d+|c)[dwmqy])*)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DateToken();

    private sealed class Parser(string text, Type type, EnumMetadata? values, DateOnly today)
    {
        private int _at;

        public bool Relative { get; private set; }

        public FilterNode Run()
        {
            var node = Or();
            Skip();
            if (_at < text.Length)
                throw new FilterSyntaxException(text[_at] == ')' ? Translations.T("There is a ')' without its '('.") : Translations.T("Unexpected '{0}'.", text[_at]));
            return node;
        }

        private FilterNode Or()
        {
            var items = new List<FilterNode> { And() };
            while (Peek('|'))
            {
                _at++;
                items.Add(And());
            }
            return items.Count == 1 ? items[0] : new FilterAny(items);
        }

        private FilterNode And()
        {
            var items = new List<FilterNode> { Unary() };
            while (Peek('&'))
            {
                _at++;
                items.Add(Unary());
            }
            return items.Count == 1 ? items[0] : new FilterAll(items);
        }

        private FilterNode Unary()
        {
            Skip();
            if (_at < text.Length && text[_at] == '(')
            {
                _at++;
                var inner = Or();
                if (!Peek(')'))
                    throw new FilterSyntaxException(Translations.T("A '(' is not closed."));
                _at++;
                return inner;
            }
            // The term runs until the next | & ) outside quotes.
            var start = _at;
            var quoted = false;
            while (_at < text.Length)
            {
                var c = text[_at];
                if (c == '\'')
                    quoted = !quoted;
                else if (!quoted && c is '|' or '&' or ')')
                    break;
                _at++;
            }
            if (quoted)
                throw new FilterSyntaxException(Translations.T("A quote (') is not closed."));
            return Term(text[start.._at].Trim());
        }

        private bool Peek(char c)
        {
            Skip();
            return _at < text.Length && text[_at] == c;
        }

        private void Skip()
        {
            while (_at < text.Length && char.IsWhiteSpace(text[_at]))
                _at++;
        }

        // ---- Terms ----

        private FilterNode Term(string raw)
        {
            if (raw.Length == 0)
                throw new FilterSyntaxException(Translations.T("A value is missing."));
            if (raw == "''")
                return new FilterTerm(FilterComparison.Empty);
            if (raw == "<>''")
                return new FilterTerm(FilterComparison.NotEmpty);
            if (raw.StartsWith("<>", StringComparison.Ordinal))
            {
                var equal = Equal(raw[2..].Trim());
                return equal is FilterTerm { Comparison: FilterComparison.Equal } term ? term with { Comparison = FilterComparison.NotEqual } : new FilterNot(equal);
            }
            if (raw.StartsWith(">=", StringComparison.Ordinal)) return Compare(FilterComparison.GreaterOrEqual, raw[2..]);
            if (raw.StartsWith("<=", StringComparison.Ordinal)) return Compare(FilterComparison.LessOrEqual, raw[2..]);
            if (raw.StartsWith('>')) return Compare(FilterComparison.Greater, raw[1..]);
            if (raw.StartsWith('<')) return Compare(FilterComparison.Less, raw[1..]);

            var range = RangeAt(raw);
            if (range >= 0)
            {
                var from = raw[..range].Trim();
                var to = raw[(range + 2)..].Trim();
                if (from.Length == 0 && to.Length == 0)
                    throw new FilterSyntaxException(Translations.T("A range needs at least one end: a..b, a.. or ..b."));
                if (from.Length == 0) return Compare(FilterComparison.LessOrEqual, to);
                if (to.Length == 0) return Compare(FilterComparison.GreaterOrEqual, from);
                CheckComparable();
                return new FilterTerm(FilterComparison.Range, Value(from), Value(to));
            }
            return Equal(raw);
        }

        /// <summary>Where the <c>..</c> of a range is, outside quotes; -1 if none.</summary>
        private static int RangeAt(string raw)
        {
            var quoted = false;
            for (var i = 0; i < raw.Length - 1; i++)
            {
                if (raw[i] == '\'') quoted = !quoted;
                else if (!quoted && raw[i] == '.' && raw[i + 1] == '.') return i;
            }
            return -1;
        }

        private FilterNode Equal(string raw)
        {
            if (raw.Length == 0)
                throw new FilterSyntaxException(Translations.T("A value is missing."));
            // @text means "case-insensitive"; text is already compared that way here.
            if (type == typeof(string) && raw.StartsWith('@'))
                raw = raw[1..];
            if (type == typeof(string) && string.Equals(raw, "%me", StringComparison.OrdinalIgnoreCase))
            {
                Relative = true;
                return new FilterTerm(FilterComparison.Equal, UserCode ?? Nobody);
            }
            if (HasWildcards(raw))
            {
                if (type != typeof(string))
                    throw new FilterSyntaxException(Translations.T("The * and ? wildcards are for text fields."));
                return new FilterTerm(FilterComparison.Like, Pattern(raw));
            }
            return new FilterTerm(FilterComparison.Equal, Value(raw));
        }

        private FilterTerm Compare(FilterComparison comparison, string raw)
        {
            CheckComparable();
            return new FilterTerm(comparison, Value(raw.Trim()));
        }

        private void CheckComparable()
        {
            if (type == typeof(bool) || EnumMetadata.IsEnum(type) || type == typeof(Guid))
                throw new FilterSyntaxException(Translations.T("Comparisons and ranges (<, >, a..b) are for numbers, dates, times and text."));
        }

        /// <summary>Whether the text has wildcards outside quotes.</summary>
        private static bool HasWildcards(string raw)
        {
            var quoted = false;
            foreach (var c in raw)
            {
                if (c == '\'') quoted = !quoted;
                else if (!quoted && c is '*' or '?') return true;
            }
            return false;
        }

        /// <summary>The wildcard pattern with quoted parts escaped (<c>\*</c>, <c>\?</c>, <c>\\</c>).</summary>
        private static string Pattern(string raw)
        {
            var pattern = new StringBuilder(raw.Length);
            var quoted = false;
            for (var i = 0; i < raw.Length; i++)
            {
                var c = raw[i];
                if (c == '\'')
                {
                    if (quoted && i + 1 < raw.Length && raw[i + 1] == '\'') { pattern.Append('\''); i++; continue; }
                    quoted = !quoted;
                    continue;
                }
                if (c == '\\' || (quoted && c is '*' or '?'))
                    pattern.Append('\\');
                pattern.Append(c);
            }
            return pattern.ToString();
        }

        /// <summary>Removes the quotes wrapping parts of the value (<c>'A|B'</c> → <c>A|B</c>; <c>''</c> inside → <c>'</c>).</summary>
        private static string Unquote(string raw)
        {
            if (!raw.Contains('\''))
                return raw;
            var value = new StringBuilder(raw.Length);
            var quoted = false;
            for (var i = 0; i < raw.Length; i++)
            {
                if (raw[i] != '\'') { value.Append(raw[i]); continue; }
                if (quoted && i + 1 < raw.Length && raw[i + 1] == '\'') { value.Append('\''); i++; continue; }
                quoted = !quoted;
            }
            return value.ToString();
        }

        // ---- Values in the field type ----

        private object Value(string raw)
        {
            var text = Unquote(raw.Trim());
            if (text.Length == 0)
                throw new FilterSyntaxException(Translations.T("A value is missing."));
            if (type == typeof(string))
                return text;
            if (type == typeof(bool))
            {
                return text.ToLowerInvariant() switch
                {
                    "yes" or "true" or "sí" or "si" or "1" => true,
                    "no" or "false" or "0" => false,
                    _ => throw new FilterSyntaxException(Translations.T("Use Yes or No.")),
                };
            }
            if (EnumMetadata.IsEnum(type))
                return Member(text);
            if (type == typeof(Guid))
                return Guid.TryParse(text, out var id) ? id : throw new FilterSyntaxException(Translations.T("'{0}' is not an id.", text));
            if (FieldControls.IsNumeric(type))
            {
                if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out var number) || decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out number))
                    return number;
                throw new FilterSyntaxException(Translations.T("'{0}' is not a number.", text));
            }
            if (type == typeof(TimeOnly))
            {
                if (TimeOnly.TryParse(text, CultureInfo.CurrentCulture, out var time) || TimeOnly.TryParse(text, CultureInfo.InvariantCulture, out time))
                    return time;
                throw new FilterSyntaxException(Translations.T("'{0}' is not a time.", text));
            }
            if (FieldControls.IsDate(type))
                return Date(text);
            return text;
        }

        private object Date(string text)
        {
            var token = DateToken().Match(text.Replace(" ", string.Empty));
            if (token.Success && (token.Groups["base"].Success || token.Groups["formula"].Length > 0))
            {
                Relative = true;
                return CalcDate(token.Groups["formula"].Value, today);
            }
            if (DateOnly.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out var day) || DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
                return day;
            if (type != typeof(DateOnly)
                && (DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)
                    || DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out at)))
                return new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc));
            throw new FilterSyntaxException(Translations.T("'{0}' is not a date (use a date, t for today or a date formula such as -7D or CM).", text));
        }

        /// <summary>
        /// An enum value by its name, its caption (the code caption, used by URLs, or the one in the user's
        /// language, typed in the pane) or, for an extensible one, its ordinal. A C# <c>enum</c> gives the member name;
        /// an <see cref="ExtensibleEnum{T}"/>, the value (including those the environment's extensions add).
        /// </summary>
        private object Member(string text)
        {
            var enumeration = values ?? EnumMetadata.Of(type);
            var value = enumeration.Parse(text);
            if (value is not null && (enumeration.IsExtensible || enumeration.Find(value) is not null))
                return enumeration.IsExtensible ? value : enumeration.NameOf(value);
            throw new FilterSyntaxException(Translations.T("Use one of: {0}.", string.Join(", ", enumeration.Selectable.Select(v => v.Caption))));
        }
    }

    /// <summary>The caption of an enum member in the user's language (<see cref="Translations"/>).</summary>
    public static string EnumText(Type enumType, string name) => Translations.Of(enumType.Assembly, EnumCaption(enumType, name));

    /// <summary>The caption of an enum member: its <c>[Caption]</c> or the name split into words (in English, the code one).</summary>
    public static string EnumCaption(Type enumType, string name)
    {
        if (enumType.GetField(name, BindingFlags.Public | BindingFlags.Static)?.GetCustomAttribute<CaptionAttribute>() is { } caption)
            return caption.Key;
        var words = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && !char.IsUpper(name[i - 1]))
                words.Append(' ');
            words.Append(name[i]);
        }
        return words.ToString();
    }
}
