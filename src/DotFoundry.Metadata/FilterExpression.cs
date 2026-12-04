using System.Globalization;
using System.Reflection;
using System.Text;
using DotFoundry.Globalization;
using System.Text.RegularExpressions;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>Una expresión de filtro ya analizada: condiciones combinadas con O (<c>|</c>), Y (<c>&amp;</c>) y negación.</summary>
public abstract record FilterNode;

/// <summary>Se cumple si se cumple alguna de las partes (<c>a|b</c>).</summary>
public sealed record FilterAny(IReadOnlyList<FilterNode> Items) : FilterNode;

/// <summary>Se cumple si se cumplen todas las partes (<c>a&amp;b</c>).</summary>
public sealed record FilterAll(IReadOnlyList<FilterNode> Items) : FilterNode;

/// <summary>Lo contrario de la parte (<c>&lt;&gt;a*</c>).</summary>
public sealed record FilterNot(FilterNode Item) : FilterNode;

/// <summary>
/// Una condición sobre el valor del campo. <see cref="Value"/> va en el tipo del campo (<c>decimal</c> para los números,
/// <see cref="DateOnly"/> o <see cref="DateTimeOffset"/> para las fechas, el nombre del miembro para un enumerado);
/// <see cref="ValueEnd"/> es el final de un <see cref="FilterComparison.Range"/>; en <see cref="FilterComparison.Like"/> el
/// valor es el patrón con <c>*</c> (cualquier texto) y <c>?</c> (un carácter).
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

/// <summary>Un texto de filtro que no se entiende; el mensaje dice qué falla y se enseña al usuario tal cual.</summary>
public sealed class FilterSyntaxException(string message) : Exception(message);

/// <summary>
/// La sintaxis de filtros, la misma en el panel de filtros, en la dirección de una lista, en un
/// <c>[FlowFilter(Filter = …)]</c> y en los widgets: <c>a|b</c> (o), <c>a&amp;b</c> (y), paréntesis, <c>a..b</c>, <c>a..</c>,
/// <c>..b</c>, <c>&lt;&gt;a</c>, <c>&lt;a</c>, <c>&lt;=a</c>, <c>&gt;a</c>, <c>&gt;=a</c>, <c>''</c> (vacío), <c>&lt;&gt;''</c>,
/// comodines <c>*</c> y <c>?</c> en texto, <c>@a</c> (sin distinguir mayúsculas, como siempre aquí) y comillas simples para
/// un valor con caracteres de la sintaxis (<c>'A|B'</c>; <c>''</c> dentro, una comilla). En fechas, además de una fecha
/// escrita: <c>t</c>/<c>today</c> y <c>w</c>/<c>workdate</c> (hoy) y fórmulas de fecha, solas o detrás de
/// hoy: <c>-7D</c>, <c>t+1M</c>, <c>-CM</c> (inicio del mes), <c>CM</c> (fin del mes), <c>CW</c>, <c>CQ</c>, <c>CY</c>,
/// <c>CM+1D</c>. En texto, <c>%me</c> es el código del usuario que consulta (<see cref="ForUser"/>), para los campos
/// <c>[UserCode]</c>. Un filtro con fechas relativas o con <c>%me</c> se vuelve a resolver cada vez que se consulta.
/// </summary>
public static class FilterExpression
{
    private static readonly AsyncLocal<string?> CurrentUserCode = new();

    /// <summary>El código de usuario que vale <c>%me</c> en lo que se consulta ahora (null: nadie, y <c>%me</c> no coincide con nada).</summary>
    public static string? UserCode => CurrentUserCode.Value;

    /// <summary>Fija el código de usuario de <c>%me</c> para lo que corre dentro (una consulta de un servicio); al liberar, vuelve el anterior.</summary>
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

    /// <summary>El valor de <c>%me</c>: el código del usuario o, sin usuario, un texto que ningún código puede tener.</summary>
    private const string Nobody = " %me";

    /// <summary>Analiza <paramref name="text"/> para un campo de tipo <paramref name="type"/>; con texto vacío devuelve null (sin filtro).</summary>
    public static FilterNode? Parse(string? text, Type type, DateTimeOffset now) => Parse(text, type, now, out _);

    /// <summary>Como <see cref="Parse(string?, Type, DateTimeOffset)"/>; <paramref name="relative"/> dice si usa hoy o una fórmula de fecha.</summary>
    public static FilterNode? Parse(string? text, Type type, DateTimeOffset now, out bool relative) => Parse(text, type, null, now, out relative);

    /// <summary>
    /// Como <see cref="Parse(string?, Type, DateTimeOffset)"/> con los valores del enumerado en el entorno
    /// (<see cref="FieldMetadata.Enum"/>): un <see cref="ExtensibleEnum{T}"/> admite los valores que le añaden las extensiones.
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

    /// <summary>El error del texto para un campo de ese tipo, o null si se entiende (lo usa el compilador de metadatos).</summary>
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
    /// Una fórmula de fecha aplicada a <paramref name="from"/>: <c>1D</c>, <c>-2W</c>, <c>1M</c>, <c>1Q</c>,
    /// <c>1Y</c>, y <c>C</c> + unidad para el final del periodo actual (o su inicio con <c>-</c>). Las semanas empiezan el lunes.
    /// </summary>
    public static DateOnly CalcDate(string formula, DateOnly from)
    {
        var day = from;
        var rest = formula.Replace(" ", string.Empty);
        if (rest.Length == 0)
            return day;
        var matches = FormulaTerm.Matches(rest);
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

    private static readonly Regex FormulaTerm = new(@"(?<sign>[+-]?)(?<amount>\d+|[cC])(?<unit>[dDwWmMqQyY])", RegexOptions.CultureInvariant);
    private static readonly Regex DateToken = new(@"^(?<base>today|workdate|t|w)?(?<formula>([+-]?(\d+|c)[dwmqy])*)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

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
            // El término llega hasta el siguiente | & ) fuera de comillas.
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

        // ---- Términos ----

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

        /// <summary>Dónde está el <c>..</c> de un rango, fuera de comillas; -1 si no hay.</summary>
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
            // @texto es «sin distinguir mayúsculas»; aquí el texto ya se compara así.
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

        /// <summary>Si el texto tiene comodines fuera de comillas.</summary>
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

        /// <summary>El patrón de comodines con lo entrecomillado escapado (<c>\*</c>, <c>\?</c>, <c>\\</c>).</summary>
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

        /// <summary>Quita las comillas que envuelven partes del valor (<c>'A|B'</c> → <c>A|B</c>; <c>''</c> dentro → <c>'</c>).</summary>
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

        // ---- Valores en el tipo del campo ----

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
            var token = DateToken.Match(text.Replace(" ", string.Empty));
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
        /// Un valor del enumerado por su nombre, su caption (el del código, que usan las direcciones, o el del idioma del
        /// usuario, que escribe en el panel) o, en un extensible, su ordinal. Un <c>enum</c> de C# da el nombre del miembro;
        /// un <see cref="ExtensibleEnum{T}"/>, el valor (con los que añaden las extensiones del entorno).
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

    /// <summary>El caption de un miembro de enumerado en el idioma del usuario (<see cref="Translations"/>).</summary>
    public static string EnumText(Type enumType, string name) => Translations.Of(enumType.Assembly, EnumCaption(enumType, name));

    /// <summary>El caption de un miembro de enumerado: su <c>[Caption]</c> o el nombre separado en palabras (en inglés, el del código).</summary>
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
