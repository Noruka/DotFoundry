using System.Text;
using System.Text.RegularExpressions;

namespace DotFoundry.Data.Querying;

/// <summary>
/// Los comodines de un filtro de texto (<c>*</c> cualquier texto, <c>?</c> un carácter; <c>\*</c>, <c>\?</c> y <c>\\</c>
/// literales, como los deja <see cref="DotFoundry.Metadata.FilterExpression"/>) en <c>ILIKE</c> de PostgreSQL o, sobre datos en
/// memoria, en una expresión regular. Sin distinguir mayúsculas en los dos.
/// </summary>
public static class Wildcards
{
    /// <summary>El patrón de <c>ILIKE</c> con <c>\</c> como carácter de escape.</summary>
    public static string ToLike(string pattern)
    {
        var like = new StringBuilder(pattern.Length + 4);
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '\\' && i + 1 < pattern.Length)
            {
                var next = pattern[++i];
                like.Append(next is '%' or '_' or '\\' ? "\\" + next : next.ToString());
                continue;
            }
            like.Append(c switch
            {
                '*' => "%",
                '?' => "_",
                '%' => @"\%",
                '_' => @"\_",
                '\\' => @"\\",
                _ => c.ToString(),
            });
        }
        return like.ToString();
    }

    /// <summary>La expresión regular equivalente, anclada al principio y al final.</summary>
    public static string ToRegex(string pattern)
    {
        var regex = new StringBuilder("^", pattern.Length + 8);
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '\\' && i + 1 < pattern.Length)
            {
                regex.Append(Regex.Escape(pattern[++i].ToString()));
                continue;
            }
            regex.Append(c switch
            {
                '*' => ".*",
                '?' => ".",
                _ => Regex.Escape(c.ToString()),
            });
        }
        return regex.Append('$').ToString();
    }

    /// <summary>Para consultas en memoria: si <paramref name="value"/> cumple la expresión de <see cref="ToRegex"/>.</summary>
    public static bool IsMatch(string? value, string regex)
        => value is not null && Regex.IsMatch(value, regex, RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
}
