using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Branding;

/// <summary>A CSS custom property of the theme (<c>--primary: oklch(0.55 0.15 50)</c>).</summary>
public sealed record ThemeVariable(string Name, string Value);

/// <summary>The theme variables of light mode (<c>:root</c>) and dark mode (<c>.dark</c>).</summary>
public sealed record ThemeVariableSet(IReadOnlyList<ThemeVariable> Light, IReadOnlyList<ThemeVariable> Dark)
{
    public static readonly ThemeVariableSet Empty = new([], []);

    public bool IsEmpty => Light.Count == 0 && Dark.Count == 0;
}

/// <summary>
/// Reads the theme variables an administrator pastes (the format of theme generators: <c>:root { --name: value; }</c>
/// and <c>.dark { … }</c>) and writes the stylesheet that overrides the built-in theme. Only custom properties with
/// plain values are accepted: no other selectors, rules, <c>url()</c> or characters that could end a declaration, so
/// the result can only change theme variables.
/// </summary>
public static partial class ThemeVariables
{
    /// <summary>The variables a primary color sets, besides <c>--primary-foreground</c>.</summary>
    private static readonly string[] PrimaryVariables = ["--primary", "--ring", "--sidebar-primary", "--sidebar-ring", "--chart-1"];

    /// <summary>
    /// Parses the text. Declarations outside any block belong to light mode; <c>@theme</c> blocks (which theme generators
    /// add for Tailwind) are skipped. Throws <see cref="BrandingException"/> (<c>DF0401</c>) on anything else.
    /// </summary>
    public static ThemeVariableSet Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return ThemeVariableSet.Empty;
        var light = new List<ThemeVariable>();
        var dark = new List<ThemeVariable>();
        var rest = Comment().Replace(text, " ");
        var position = 0;
        foreach (Match block in Block().Matches(rest))
        {
            AddLoose(rest[position..block.Index], light);
            position = block.Index + block.Length;
            var selector = Whitespace().Replace(block.Groups["selector"].Value.Trim(), " ");
            if (selector.StartsWith('@')) continue;
            var target = selector switch
            {
                ":root" => light,
                ".dark" or ":root.dark" or "html.dark" => dark,
                _ => throw Invalid(T("Only :root and .dark blocks are accepted, not '{0}'.", selector)),
            };
            AddDeclarations(block.Groups["body"].Value, target);
        }
        AddLoose(rest[position..], light);
        return new ThemeVariableSet(light, dark);
    }

    /// <summary>
    /// The variables a primary color in <c>#rrggbb</c> sets: the primary and its ring, sidebar and first chart color,
    /// with white or near-black text on it, whichever contrasts more. The primary is also the color of links and of the
    /// focus ring, so a color that would not reach 4.5:1 against the page is darkened (light mode) or lightened (dark
    /// mode) until it does (<see cref="Readable"/>).
    /// </summary>
    public static IReadOnlyList<ThemeVariable> ForPrimary(string hex, bool dark = false)
    {
        var readable = Readable(hex, dark ? DarkBackground : LightBackground);
        return [.. PrimaryVariables.Select(name => new ThemeVariable(name, readable)),
            new ThemeVariable("--primary-foreground", Foreground(readable)), new ThemeVariable("--sidebar-primary-foreground", Foreground(readable))];
    }

    /// <summary>
    /// The color itself when it reaches 4.5:1 against the background (<c>#rrggbb</c>); otherwise the color mixed in 5 %
    /// steps toward black (light background) or white (dark background) until it does.
    /// </summary>
    public static string Readable(string hex, string background)
    {
        var target = Luminance(background) > 0.5 ? (0, 0, 0) : (255, 255, 255);
        var (r, g, b) = (Byte(hex, 1), Byte(hex, 3), Byte(hex, 5));
        for (var step = 0; step <= 20; step++)
        {
            var amount = step / 20.0;
            var candidate = string.Create(CultureInfo.InvariantCulture, $"#{Mix(r, target.Item1, amount):x2}{Mix(g, target.Item2, amount):x2}{Mix(b, target.Item3, amount):x2}");
            if (Contrast(candidate, background) >= 4.5) return step == 0 ? hex : candidate;
        }
        return target == (0, 0, 0) ? "#000000" : "#ffffff";

        static int Mix(int from, int to, double amount) => (int)Math.Round(from + (to - from) * amount);
    }

    /// <summary>WCAG contrast ratio of two colors in <c>#rrggbb</c>.</summary>
    public static double Contrast(string first, string second)
    {
        var (a, b) = (Luminance(first), Luminance(second));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    /// <summary>White or near-black, whichever contrasts more with the color (<c>#rrggbb</c>).</summary>
    public static string Foreground(string hex)
    {
        var luminance = Luminance(hex);
        var onWhite = 1.05 / (luminance + 0.05);
        var onDark = (luminance + 0.05) / (Luminance(Dark) + 0.05);
        return onWhite >= onDark ? Light : Dark;
    }

    /// <summary>The stylesheet: light-mode variables in <c>:root</c> and dark-mode ones in <c>.dark</c>; later ones win.</summary>
    public static string Css(ThemeVariableSet set)
    {
        var css = new StringBuilder();
        Write(css, ":root", set.Light);
        Write(css, ".dark", set.Dark);
        return css.ToString();
    }

    /// <summary>Whether the text is a color in <c>#rrggbb</c>, the format of the color picker.</summary>
    public static bool IsHexColor(string? value) => value is not null && HexColor().IsMatch(value);

    private const string Light = "#ffffff";
    private const string Dark = "#1c1917";

    // The built-in theme's page backgrounds (--background in theme.css) in sRGB.
    private const string LightBackground = "#fcfaf7";
    private const string DarkBackground = "#130e0b";

    private static void Write(StringBuilder css, string selector, IReadOnlyList<ThemeVariable> variables)
    {
        if (variables.Count == 0) return;
        css.Append(selector).Append(" {\n");
        foreach (var variable in variables)
            css.Append("  ").Append(variable.Name).Append(": ").Append(variable.Value).Append(";\n");
        css.Append("}\n");
    }

    private static void AddLoose(string text, List<ThemeVariable> target)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (text.Contains('{') || text.Contains('}'))
            throw Invalid(T("The theme variables have a block that is not closed or not opened."));
        AddDeclarations(text, target);
    }

    private static void AddDeclarations(string body, List<ThemeVariable> target)
    {
        foreach (var raw in body.Split(';'))
        {
            var declaration = raw.Trim();
            if (declaration.Length == 0) continue;
            var colon = declaration.IndexOf(':');
            if (colon <= 0)
                throw Invalid(T("'{0}' is not a variable declaration (--name: value).", Shorten(declaration)));
            var name = declaration[..colon].Trim().ToLowerInvariant();
            var value = Whitespace().Replace(declaration[(colon + 1)..].Trim(), " ");
            if (!VariableName().IsMatch(name))
                throw Invalid(T("'{0}' is not a theme variable: only custom properties that start with -- are accepted.", Shorten(name)));
            if (value.Length == 0 || value.Length > 200 || !SafeValue().IsMatch(value) || value.Contains("url(", StringComparison.OrdinalIgnoreCase)
                || value.Contains("expression(", StringComparison.OrdinalIgnoreCase))
                throw Invalid(T("The value of {0} is not accepted: use colors, numbers, lengths or font names.", name));
            target.RemoveAll(v => v.Name == name);
            target.Add(new ThemeVariable(name, value));
        }
    }

    private static double Luminance(string hex)
    {
        double Channel(int start)
        {
            var c = int.Parse(hex.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
    }

    private static int Byte(string hex, int start) => int.Parse(hex.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static string Shorten(string text) => text.Length <= 40 ? text : text[..40] + "…";

    private static BrandingException Invalid(string message) => new(BrandingErrors.InvalidThemeVariables, message);

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"(?<selector>[^{};]+)\{(?<body>[^{}]*)\}")]
    private static partial Regex Block();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex("^--[a-z0-9][a-z0-9-]{0,62}$")]
    private static partial Regex VariableName();

    [GeneratedRegex("""^[A-Za-z0-9#%.,()/+*\- '"]+$""")]
    private static partial Regex SafeValue();

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex HexColor();
}
