using System.ComponentModel.DataAnnotations;
using DotFoundry.ControlPlane;
using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Runtime.Branding;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Platform;

/// <summary>
/// The instance branding in the Admin center: a virtual table over the control plane's <see cref="InstanceBranding"/>
/// (<see cref="PlatformBrandingSource"/>). The read-only fields show the host's configuration each empty field falls
/// back to.
/// </summary>
[Table("platform_branding", Type = TableType.Virtual), Caption("Branding")]
public class PlatformBranding : SetupTable
{
    [MaxLength(60), Field("app_name"), Caption("App name")]
    public string? AppName { get; set; }

    [MaxLength(60), Field("subtitle"), Caption("Subtitle")]
    public string? Subtitle { get; set; }

    [Field("hide_subtitle"), Caption("Hide subtitle")]
    public bool HideSubtitle { get; set; }

    [MaxLength(60), Field("icon"), Caption("Icon")]
    public string? Icon { get; set; }

    [MaxLength(20), Field("icon_background"), Caption("Icon background")]
    public string? IconBackground { get; set; }

    [MaxLength(20), Field("icon_foreground"), Caption("Icon color")]
    public string? IconForeground { get; set; }

    [MaxLength(500), Field("favicon"), Caption("Tab icon file")]
    public string? Favicon { get; set; }

    [MaxLength(20), Field("primary_color"), Caption("Primary color")]
    public string? PrimaryColor { get; set; }

    [MaxLength(20), Field("primary_color_dark"), Caption("Primary color (dark mode)")]
    public string? PrimaryColorDark { get; set; }

    [MaxLength(20000), Field("theme_variables"), Caption("Theme variables")]
    public string? ThemeVariables { get; set; }

    [MaxLength(60), Field("configured_app_name"), Caption("Configured name")]
    public string ConfiguredAppName { get; set; } = string.Empty;

    [MaxLength(60), Field("configured_icon"), Caption("Configured icon")]
    public string ConfiguredIcon { get; set; } = string.Empty;
}

/// <summary>
/// "Branding": the name, icon and theme colors of the whole instance, for platform staff. Each empty field keeps the host's
/// configuration (<c>DotFoundry:Branding</c>); "Apply" reloads the page to show the new look.
/// </summary>
[Page(UsageCategory.Administration), Caption("Branding"), AdminCenterPage]
public class PlatformBrandingCard : SetupPage<PlatformBranding>
{
    protected override void Build(CardBuilder<PlatformBranding> card)
    {
        card.Group("Name", g =>
        {
            g.Description("What the header, the sign-in screen and the browser tab show. Empty fields keep the host configuration.");
            g.Field(b => b.AppName).Help("The name of the application. Empty: the configured one.");
            g.Field(b => b.ConfiguredAppName).ReadOnly().Help("DotFoundry:Branding:AppName in the host configuration.");
            g.Field(b => b.Subtitle).Help("The small line under the name. Empty: the configured one, or \"Platform\".");
            g.Field(b => b.HideSubtitle).Help("Shows only the name, without the line under it.");
        });
        card.Group("Icon", g =>
        {
            g.Description("The icon of the header, drawn on a colored square; the browser tab uses the same drawing.");
            g.Field(b => b.Icon).Help("A Lucide icon name (lucide.dev/icons), such as rocket or building-2. Empty: the configured one.");
            g.Field(b => b.ConfiguredIcon).ReadOnly().Help("DotFoundry:Branding:Icon in the host configuration.");
            g.Field(b => b.IconBackground).Control(FieldControl.Color).Help("The square behind the icon in the tab and the color of the browser bar on phones. Empty: the primary color.");
            g.Field(b => b.IconForeground).Control(FieldControl.Color).Help("The lines of the icon in the tab. Empty: white or black, whichever reads better on the background.");
            g.Field(b => b.Favicon).Control(FieldControl.Url).FullWidth()
                .Help("Your own tab icon instead of the drawn one: a .svg, .png or .ico file in the host (/brand/icon.svg) or an https address.");
        });
        card.Group("Theme", g =>
        {
            g.Description("The colors of buttons, links, selections and charts. The text on the primary color is set to white or black, whichever contrasts more, and a primary too light (or, in dark mode, too dark) to read as link text on the page is adjusted until it reaches 4.5:1.");
            g.Field(b => b.PrimaryColor).Control(FieldControl.Color).Help("The main color of the theme in light mode. Empty: the built-in one.");
            g.Field(b => b.PrimaryColorDark).Control(FieldControl.Color).Help("The main color in dark mode. Empty: the light mode one, or the built-in one.");
            g.Field(b => b.ThemeVariables).Control(FieldControl.Textarea).FullWidth()
                .Help("To change any other color or the fonts: paste theme variables as :root { --name: value; } and .dark { … } blocks, the format of shadcn/ui theme generators. They apply after the primary color.");
        });
    }

    [PageAction("Apply", Icon = Icon.Check, Promoted = true, Tooltip = "Reloads the page to show the saved name, icon and colors. Other users see them when they open or reload a page.")]
    public void Apply(ActionContext<PlatformBranding> context) => context.Hyperlink("/" + AdminCenter.PathSegment + "/branding");

    [PageAction("Reset to defaults", Icon = Icon.RotateCcw, Destructive = true, Confirm = "Every field goes back to the host configuration and the built-in theme.")]
    public async Task Reset(ActionContext<PlatformBranding> context, InstanceBrandingService branding, IAdminCenterAccess access, CancellationToken cancellationToken)
    {
        access.Scope(context.User).RequireStaff();
        await branding.ResetAsync(cancellationToken);
        context.Hyperlink("/" + AdminCenter.PathSegment + "/branding");
    }
}

/// <summary>The instance branding: only platform staff see and change it.</summary>
public sealed class PlatformBrandingSource(InstanceBrandingService branding, IAdminCenterAccess access, ICurrentUser user) : TableSource<PlatformBranding>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Modify;

    public override bool CanAccess(ICurrentUser user) => access.Scope(user).IsStaff;

    public override async Task<IReadOnlyList<PlatformBranding>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => [Row(await branding.ReadAsync(cancellationToken))];

    public override async Task<PlatformBranding> ModifyAsync(PlatformBranding row, CancellationToken cancellationToken)
    {
        access.Scope(user).RequireStaff();
        return Row(await branding.SaveAsync(new InstanceBranding
        {
            AppName = row.AppName, Subtitle = row.Subtitle, HideSubtitle = row.HideSubtitle, Icon = row.Icon, Favicon = row.Favicon,
            IconBackground = row.IconBackground, IconForeground = row.IconForeground, PrimaryColor = row.PrimaryColor,
            PrimaryColorDark = row.PrimaryColorDark, ThemeVariables = row.ThemeVariables,
        }, cancellationToken));
    }

    private PlatformBranding Row(InstanceBranding settings) => new()
    {
        AppName = settings.AppName, Subtitle = settings.Subtitle, HideSubtitle = settings.HideSubtitle, Icon = settings.Icon, Favicon = settings.Favicon,
        IconBackground = settings.IconBackground, IconForeground = settings.IconForeground, PrimaryColor = settings.PrimaryColor,
        PrimaryColorDark = settings.PrimaryColorDark, ThemeVariables = settings.ThemeVariables,
        ConfiguredAppName = branding.Configured.AppName, ConfiguredIcon = branding.Configured.Icon,
        SystemModifiedAt = settings.SystemModifiedAt,
    };
}
