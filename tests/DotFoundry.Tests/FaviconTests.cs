using DotFoundry.UI.Branding;
using DotFoundry.Runtime.Branding;

namespace DotFoundry.Tests;

/// <summary>The tab icon drawn with the brand (DotFoundry:Branding).</summary>
public sealed class FaviconTests
{
    [Fact]
    public void Default_icon_is_the_anvil_on_ember()
    {
        var branding = new BrandingOptions();
        Assert.True(InstanceBrandingService.Compose(branding, null).UsesDefaultIcon);
        var svg = Favicon.Svg(branding.Icon, branding.IconBackground, branding.IconForeground);
        Assert.Contains("fill=\"#b45000\"", svg);
        Assert.Contains("color=\"#fcfaf7\"", svg);
        Assert.Contains("rx=\"7\"", svg);
        Assert.Contains("<path", svg);
    }

    [Fact]
    public void Static_svg_matches_the_generated_one()
    {
        var branding = new BrandingOptions();
        var file = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "DotFoundry.UI", "wwwroot", "favicon", "favicon.svg");
        Assert.Equal(Favicon.Svg(branding.Icon, branding.IconBackground, branding.IconForeground).Trim().ReplaceLineEndings("\n"),
            File.ReadAllText(file).Trim().ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Other_icon_and_colours_are_not_the_default_and_are_encoded()
    {
        var branding = new BrandingOptions { Icon = "rocket", IconBackground = "oklch(0.5 0.2 250)\"" };
        Assert.False(InstanceBrandingService.Compose(branding, null).UsesDefaultIcon);
        var svg = Favicon.Svg(branding.Icon, branding.IconBackground, branding.IconForeground, rounded: false);
        Assert.Contains("&quot;", svg);
        Assert.DoesNotContain("rx=", svg);
    }

    [Fact]
    public void Unknown_icon_falls_back_to_the_anvil()
    {
        Assert.Equal(Favicon.Svg("anvil", "#000", "#fff"), Favicon.Svg("no-such-icon", "#000", "#fff"));
    }
}
