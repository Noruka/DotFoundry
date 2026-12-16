using DotFoundry.Pages;
namespace DotFoundry.Runtime.Branding;

/// <summary>
/// Branding of the app built with DotFoundry (section <c>DotFoundry:Branding</c>; in a deployment,
/// <c>DotFoundry__Branding__AppName</c>…): whoever sells their app built with DotFoundry sets its name here, and the
/// header, the sign-in screen and the tab title show it. "Made with DotFoundry" stays in the footer of the account
/// screens. Platform staff can override each value from the Admin center (<see cref="InstanceBrandingService"/>).
/// </summary>
public sealed class BrandingOptions
{
    public const string Section = "DotFoundry:Branding";

    /// <summary>App name in the header and in the browser title.</summary>
    public string AppName { get; set; } = "DotFoundry";

    /// <summary>Small line under the name; empty means not rendered. Defaults to the translated "Platform".</summary>
    public string? Subtitle { get; set; }

    /// <summary>The DotFoundry Lucide icon.</summary>
    public const string DefaultIcon = DotFoundry.Pages.Icon.Anvil;

    /// <summary>
    /// Lucide icon (a <c>LucideIcon</c> name) on the theme's primary color; also draws <c>/favicon.svg</c>.
    /// </summary>
    public string Icon { get; set; } = DefaultIcon;

    /// <summary>
    /// Custom tab icon: address of an <c>.svg</c>, <c>.png</c> or <c>.ico</c> file (in the host's <c>wwwroot</c>, with
    /// a leading slash, or a full URL). Empty means it is drawn from <see cref="Icon"/>.
    /// </summary>
    public string? Favicon { get; set; }

    /// <summary>180×180 icon for the iOS home screen; empty uses <see cref="Favicon"/>'s or DotFoundry's.</summary>
    public string? AppleTouchIcon { get; set; }

    /// <summary>The Ember theme's primary and the text color on it: the colors of the default icon.</summary>
    public const string DefaultIconBackground = "#b45000";
    public const string DefaultIconForeground = "#fcfaf7";

    /// <summary>Background of the drawn icon and color of the mobile browser bar: the Ember theme's primary.</summary>
    public string IconBackground { get; set; } = DefaultIconBackground;

    /// <summary>Stroke color of the drawn icon: the text color on the theme's primary.</summary>
    public string IconForeground { get; set; } = DefaultIconForeground;
}
