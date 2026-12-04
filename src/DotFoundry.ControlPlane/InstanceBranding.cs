using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.ControlPlane;

/// <summary>
/// The look of the whole instance, set by platform staff in the Admin center: name, icon and theme colors. Each empty
/// field keeps the host's configuration (<c>DotFoundry:Branding</c>) or the built-in theme.
/// </summary>
[Table("instance_branding", DataPerCompany = false), Caption("Branding")]
public class InstanceBranding : SetupTable
{
    [MaxLength(60), Field("app_name"), Caption("App name")]
    public string? AppName { get; set; }

    [MaxLength(60), Field("subtitle"), Caption("Subtitle")]
    public string? Subtitle { get; set; }

    [Field("hide_subtitle"), Caption("Hide subtitle")]
    public bool HideSubtitle { get; set; }

    [MaxLength(60), Field("icon"), Caption("Icon")]
    public string? Icon { get; set; }

    [MaxLength(500), Field("favicon"), Caption("Tab icon file")]
    public string? Favicon { get; set; }

    [MaxLength(20), Field("icon_background"), Caption("Icon background")]
    public string? IconBackground { get; set; }

    [MaxLength(20), Field("icon_foreground"), Caption("Icon color")]
    public string? IconForeground { get; set; }

    [MaxLength(20), Field("primary_color"), Caption("Primary color")]
    public string? PrimaryColor { get; set; }

    [MaxLength(20), Field("primary_color_dark"), Caption("Primary color (dark mode)")]
    public string? PrimaryColorDark { get; set; }

    /// <summary>Theme variables pasted as <c>:root { --name: value; }</c> and <c>.dark { … }</c> blocks.</summary>
    [MaxLength(20000), Field("theme_variables"), Caption("Theme variables")]
    public string? ThemeVariables { get; set; }
}
