using System.Text.RegularExpressions;

namespace DotFoundry.UI.Pages;

/// <summary>Regular expressions of the components, compiled at build time (the generator does not see the code of a .razor file).</summary>
internal static partial class TextPatterns
{
    [GeneratedRegex("<[^>]+>")]
    public static partial Regex HtmlTag();

    [GeneratedRegex(@"\s+")]
    public static partial Regex Whitespace();

    /// <summary>Thirty characters in a row without a space.</summary>
    [GeneratedRegex(@"\S{30}")]
    public static partial Regex LongWord();
}
