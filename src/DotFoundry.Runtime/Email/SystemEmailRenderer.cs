using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace DotFoundry.Runtime.Email;

/// <summary>
/// Turns a system email template into the email that is sent: the <c>{{Placeholder}}</c> values are filled in, the
/// Markdown body becomes HTML and goes inside a fixed layout that takes the instance's name and color. The Markdown is a
/// small, safe subset: paragraphs, line breaks, <c>**bold**</c>, <c>*italic*</c>, <c>[text](https://…)</c> links, <c>- </c>
/// bullet lists and a paragraph that is only a link, which is drawn as a button. Everything else is escaped text.
/// </summary>
public static partial class SystemEmailRenderer
{
    /// <summary>Placeholders whose value is an address: they are inserted as they are, so they can be a link's target.</summary>
    public static readonly IReadOnlySet<string> AddressPlaceholders = new HashSet<string>(StringComparer.Ordinal) { "Link", "InstanceUrl" };

    [GeneratedRegex(@"\{\{\s*([A-Za-z][A-Za-z0-9]*)\s*\}\}")]
    private static partial Regex PlaceholderPattern();

    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)\)")]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"\*\*(.+?)\*\*")]
    private static partial Regex BoldPattern();

    [GeneratedRegex(@"(?<![\*\\])\*(?!\s)(.+?)(?<![\s\\])\*")]
    private static partial Regex ItalicPattern();

    [GeneratedRegex(@"^\[([^\]]+)\]\(([^)\s]+)\)$")]
    private static partial Regex ButtonPattern();

    /// <summary>The placeholders a text uses, in order of first appearance.</summary>
    public static IReadOnlyList<string> PlaceholdersOf(string? text)
        => string.IsNullOrEmpty(text) ? [] : [.. PlaceholderPattern().Matches(text).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal)];

    /// <summary>The subject with its values; line breaks become spaces.</summary>
    public static string Subject(string subject, IReadOnlyDictionary<string, string?> values)
        => Fill(subject, values, markdown: false).ReplaceLineEndings(" ").Trim();

    /// <summary>The whole HTML email: the layout with the body inside.</summary>
    public static string Html(string body, IReadOnlyDictionary<string, string?> values, string appName, string accentColor, string footer)
    {
        var content = Markdown(Fill(body, values, markdown: true), accentColor);
        var accent = IsColor(accentColor) ? accentColor : "#ad4a00";
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"></head>");
        html.Append("<body style=\"margin:0;padding:0;background:#f4f4f5;font-family:-apple-system,'Segoe UI',Roboto,Helvetica,Arial,sans-serif;color:#18181b;\">");
        html.Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"background:#f4f4f5;padding:24px 0;\"><tr><td align=\"center\">");
        html.Append("<table role=\"presentation\" width=\"560\" cellpadding=\"0\" cellspacing=\"0\" style=\"max-width:560px;width:100%;background:#ffffff;border-radius:8px;overflow:hidden;\">");
        html.Append("<tr><td style=\"background:").Append(accent).Append(";padding:16px 24px;color:").Append(Foreground(accent))
            .Append(";font-size:18px;font-weight:600;\">").Append(WebUtility.HtmlEncode(appName)).Append("</td></tr>");
        html.Append("<tr><td style=\"padding:24px;font-size:15px;line-height:1.5;\">").Append(content).Append("</td></tr>");
        html.Append("<tr><td style=\"padding:16px 24px;border-top:1px solid #e4e4e7;font-size:12px;color:#71717a;\">").Append(WebUtility.HtmlEncode(footer)).Append("</td></tr>");
        html.Append("</table></td></tr></table></body></html>");
        return html.ToString();
    }

    /// <summary>
    /// Fills the values. In the body, a value that is not an address has its Markdown characters escaped, so a name
    /// cannot add a link or formatting.
    /// </summary>
    public static string Fill(string text, IReadOnlyDictionary<string, string?> values, bool markdown)
        => PlaceholderPattern().Replace(text, match =>
        {
            var name = match.Groups[1].Value;
            if (!values.TryGetValue(name, out var value) || value is null) return string.Empty;
            return markdown && !AddressPlaceholders.Contains(name) ? EscapeMarkdown(value) : value;
        });

    /// <summary>The body's Markdown subset as HTML.</summary>
    public static string Markdown(string text, string accentColor)
    {
        var accent = IsColor(accentColor) ? accentColor : "#ad4a00";
        var html = new StringBuilder();
        foreach (var block in BlankLine().Split(text.ReplaceLineEndings("\n").Trim()))
        {
            var lines = block.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).ToList();
            if (lines.Count == 0) continue;
            if (lines.All(l => l.StartsWith("- ", StringComparison.Ordinal) || l.StartsWith("* ", StringComparison.Ordinal)))
            {
                html.Append("<ul style=\"margin:0 0 16px 0;padding-left:20px;\">");
                foreach (var line in lines)
                    html.Append("<li>").Append(Inline(line[2..].Trim(), accent)).Append("</li>");
                html.Append("</ul>");
                continue;
            }
            if (lines.Count == 1 && ButtonPattern().Match(lines[0].Trim()) is { Success: true } button && SafeUrl(Unescape(button.Groups[2].Value)) is { } target)
            {
                html.Append("<p style=\"margin:8px 0 24px 0;\"><a href=\"").Append(WebUtility.HtmlEncode(target))
                    .Append("\" style=\"display:inline-block;background:").Append(accent).Append(";color:").Append(Foreground(accent))
                    .Append(";text-decoration:none;padding:10px 20px;border-radius:6px;font-weight:600;\">")
                    .Append(WebUtility.HtmlEncode(Unescape(button.Groups[1].Value))).Append("</a></p>");
                continue;
            }
            html.Append("<p style=\"margin:0 0 16px 0;\">").Append(string.Join("<br>", lines.Select(l => Inline(l, accent)))).Append("</p>");
        }
        return html.ToString();
    }

    /// <summary>One line: links, bold and italic over escaped text.</summary>
    private static string Inline(string text, string accent)
    {
        var parts = new StringBuilder();
        var last = 0;
        foreach (Match link in LinkPattern().Matches(text))
        {
            if (IsEscaped(text, link.Index)) continue;
            parts.Append(Emphasis(text[last..link.Index]));
            var target = SafeUrl(Unescape(link.Groups[2].Value));
            if (target is null)
                parts.Append(Emphasis(link.Value));
            else
                parts.Append("<a href=\"").Append(WebUtility.HtmlEncode(target)).Append("\" style=\"color:").Append(accent).Append(";\">")
                    .Append(Emphasis(link.Groups[1].Value)).Append("</a>");
            last = link.Index + link.Length;
        }
        parts.Append(Emphasis(text[last..]));
        return parts.ToString();
    }

    private static string Emphasis(string text)
    {
        var encoded = WebUtility.HtmlEncode(text);
        encoded = BoldPattern().Replace(encoded, "<strong>$1</strong>");
        encoded = ItalicPattern().Replace(encoded, "<em>$1</em>");
        return Unescape(encoded);
    }

    private static bool IsEscaped(string text, int index) => index > 0 && text[index - 1] == '\\';

    private const string MarkdownCharacters = "\\*_[]()`";

    /// <summary>Escapes the characters the Markdown subset gives meaning to.</summary>
    public static string EscapeMarkdown(string value)
    {
        var escaped = new StringBuilder(value.Length + 8);
        foreach (var ch in value)
        {
            if (MarkdownCharacters.Contains(ch)) escaped.Append('\\');
            escaped.Append(ch);
        }
        return escaped.ToString();
    }

    private static string Unescape(string text)
    {
        var plain = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length && MarkdownCharacters.Contains(text[i + 1]))
                i++;
            plain.Append(text[i]);
        }
        return plain.ToString();
    }

    /// <summary>Only http(s) and mailto addresses become links.</summary>
    private static string? SafeUrl(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" or "mailto" ? uri.AbsoluteUri : null;

    private static bool IsColor(string? color) => color is { Length: 7 } && color[0] == '#' && color.Skip(1).All(char.IsAsciiHexDigit);

    /// <summary>White or black, whichever reads better on the color.</summary>
    private static string Foreground(string color)
    {
        if (!IsColor(color)) return "#ffffff";
        var r = Convert.ToInt32(color[1..3], 16) / 255.0;
        var g = Convert.ToInt32(color[3..5], 16) / 255.0;
        var b = Convert.ToInt32(color[5..7], 16) / 255.0;
        static double Linear(double c) => c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        var luminance = 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
        return luminance > 0.179 ? "#000000" : "#ffffff";
    }

    [GeneratedRegex(@"\n\s*\n")]
    private static partial Regex BlankLine();
}
