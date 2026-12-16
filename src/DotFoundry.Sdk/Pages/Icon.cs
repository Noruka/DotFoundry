using System.Reflection;

namespace DotFoundry.Pages;

/// <summary>
/// The built-in icons: every Lucide icon the UI ships, as a constant whose value is the icon name
/// (<c>Icon.ShoppingCart</c> is <c>"shopping-cart"</c>). Use them wherever the SDK takes an icon:
/// <c>[PageAction("Post", Icon = Icon.Send)]</c>, <c>cue.Icon(Icon.Users)</c>. The analyzer rejects a name that is not
/// one of these nor an icon of an extension (<c>DF0480</c>). An extension adds its own icons as SVG files in its
/// <c>Icons/</c> folder, which become constants of its generated <c>ExtensionIcons</c> class.
/// </summary>
/// <remarks>
/// In a class that has a member named <c>Icon</c> of its own, the name resolves to that member: write
/// <c>Pages.Icon.Check</c> or <c>DotFoundry.Pages.Icon.Check</c> there.
/// </remarks>
[IconCatalog]
public static partial class Icon
{
    private static readonly Lazy<HashSet<string>> Names = new(() => typeof(Icon)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.IsLiteral)
        .Select(f => (string)f.GetRawConstantValue()!)
        .ToHashSet(StringComparer.Ordinal));

    /// <summary>Every built-in icon name.</summary>
    public static IReadOnlyCollection<string> All => Names.Value;

    /// <summary>Whether <paramref name="name"/> is a built-in icon (<c>shopping-cart</c>).</summary>
    public static bool IsBuiltIn(string? name) => name is not null && Names.Value.Contains(name);

    /// <summary>
    /// Whether <paramref name="name"/> names an icon of an extension: <c>{extension id}:{file name}</c>, such as
    /// <c>acme.customers:truck-trailer</c> for <c>Icons/truck-trailer.svg</c> of <c>acme.customers</c>.
    /// </summary>
    public static bool IsExtensionIcon(string? name) => name?.Contains(':') == true;
}

/// <summary>
/// Marks a class whose <c>const string</c> fields are icon names: <see cref="Icon"/> and the <c>ExtensionIcons</c> class
/// generated in each extension. The analyzer accepts the values of these constants as icons.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class IconCatalogAttribute : Attribute;

/// <summary>
/// Marks a property or parameter that takes an icon name, so the analyzer checks the value (<c>DF0480</c>, <c>DF0481</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, Inherited = false)]
public sealed class IconNameAttribute : Attribute;
