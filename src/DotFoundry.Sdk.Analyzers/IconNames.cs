using System.Linq;
using System.Text.RegularExpressions;

namespace DotFoundry.Sdk.Analyzers;

/// <summary>Icon naming shared by the analyzer and the <c>ExtensionIcons</c> generator.</summary>
internal static class IconNames
{
    private static readonly Regex FileName = new("^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.CultureInvariant);

    /// <summary>An icon file name: lowercase words joined by hyphens, like the built-in icons.</summary>
    public static bool IsValidFileName(string name) => FileName.IsMatch(name);

    /// <summary><c>truck-trailer</c> → <c>TruckTrailer</c>; a name starting with a digit gets an underscore (<c>_3dBox</c>).</summary>
    public static string MemberName(string name)
    {
        var member = string.Concat(name.Split('-').Where(w => w.Length > 0).Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1)));
        return member.Length > 0 && char.IsDigit(member[0]) ? "_" + member : member;
    }

    /// <summary>The value of an extension icon: <c>{extension id}:{file name}</c>.</summary>
    public static string ExtensionIcon(string extensionId, string name) => extensionId.ToLowerInvariant() + ":" + name;
}
