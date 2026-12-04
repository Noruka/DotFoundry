using System.Text;
using System.Text.RegularExpressions;

namespace DotFoundry.Data.Querying;

/// <summary>
/// Text filter wildcards (<c>*</c> any text, <c>?</c> one character; <c>\*</c>, <c>\?</c> and <c>\\</c>
/// literals, as <see cref="DotFoundry.Metadata.FilterExpression"/> leaves them) converted to PostgreSQL <c>ILIKE</c> or, for
/// in-memory data, to a regular expression. Case-insensitive in both.
/// </summary>
public static class Wildcards
{
    /// <summary>The <c>ILIKE</c> pattern with <c>\</c> as the escape character.</summary>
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

    /// <summary>The equivalent regular expression, anchored at start and end.</summary>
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

    /// <summary>For in-memory queries: whether <paramref name="value"/> matches the <see cref="ToRegex"/> expression.</summary>
    public static bool IsMatch(string? value, string regex)
        => value is not null && Regex.IsMatch(value, regex, RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
}
