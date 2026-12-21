using DotFoundry.ControlPlane;
using DotFoundry.Runtime.Branding;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;
using DotFoundry.UI.Branding;
using Microsoft.Extensions.DependencyInjection;

namespace DotFoundry.Tests;

/// <summary>Instance branding from the Admin center: validation, the theme stylesheet and the settings over the host configuration.</summary>
public class BrandingTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private sealed class AnyIcon : IIconCatalog
    {
        public bool Exists(string name) => name != "no-such-icon";
    }

    [Fact]
    public void Theme_variables_are_read_from_root_and_dark_blocks()
    {
        var set = ThemeVariables.Parse("""
            /* from a theme generator */
            :root {
              --primary: oklch(0.6 0.2 250);
              --radius: 0.5rem;
              --font-sans: "Inter", sans-serif;
            }
            .dark { --primary: #3b82f6; }
            @theme inline { --color-primary: var(--primary); }
            --ring: #000000;
            """);
        Assert.Equal(["--primary", "--radius", "--font-sans", "--ring"], set.Light.Select(v => v.Name));
        Assert.Equal("oklch(0.6 0.2 250)", set.Light[0].Value);
        Assert.Equal(new ThemeVariable("--primary", "#3b82f6"), Assert.Single(set.Dark));
        Assert.Equal(":root {\n  --primary: oklch(0.6 0.2 250);\n  --radius: 0.5rem;\n  --font-sans: \"Inter\", sans-serif;\n  --ring: #000000;\n}\n.dark {\n  --primary: #3b82f6;\n}\n",
            ThemeVariables.Css(set));
        Assert.True(ThemeVariables.Parse("  ").IsEmpty);
    }

    [Theory]
    [InlineData("body { --primary: red; }")]
    [InlineData(":root { color: red; }")]
    [InlineData(":root { --bg: url(https://example.com/x.png); }")]
    [InlineData(":root { --bg: red } } body { color: red; }")]
    [InlineData(":root { --bg: <script>; }")]
    [InlineData(":root { --bg: \\61; }")]
    [InlineData(":root { --primary: red;")]
    public void Anything_but_plain_variables_is_rejected(string text)
    {
        var error = Assert.Throws<BrandingException>(() => ThemeVariables.Parse(text));
        Assert.Equal(BrandingErrors.InvalidThemeVariables, error.Code);
    }

    [Theory]
    [InlineData("#ffffff", "#1c1917")]
    [InlineData("#b45000", "#ffffff")]
    [InlineData("#facc15", "#1c1917")]
    [InlineData("#1e3a8a", "#ffffff")]
    public void Text_on_the_primary_is_white_or_dark_by_contrast(string primary, string foreground)
        => Assert.Equal(foreground, ThemeVariables.Foreground(primary));

    [Theory]
    [InlineData("#b45000", "#fcfaf7")]
    [InlineData("#facc15", "#fcfaf7")]
    [InlineData("#1e3a8a", "#130e0b")]
    [InlineData("#f97316", "#130e0b")]
    public void A_primary_is_made_readable_against_the_page(string primary, string background)
    {
        var readable = ThemeVariables.Readable(primary, background);
        Assert.True(ThemeVariables.Contrast(readable, background) >= 4.5, readable);
        if (ThemeVariables.Contrast(primary, background) >= 4.5) Assert.Equal(primary, readable);
        else Assert.NotEqual(primary, readable);
    }

    [Fact]
    public void Settings_override_the_configuration()
    {
        var configured = new BrandingOptions { AppName = "Configured", Subtitle = "Configured subtitle" };
        Assert.Null(InstanceBrandingService.Compose(configured, null).ThemeCss);
        Assert.Null(InstanceBrandingService.Compose(configured, new InstanceBranding()).ThemeCss);

        var branding = InstanceBrandingService.Compose(configured, new InstanceBranding
        {
            AppName = "Fabrikam", HideSubtitle = true, Icon = "rocket", PrimaryColor = "#1e3a8a", ThemeVariables = ":root { --radius: 0.25rem; }",
        });
        Assert.Equal("Fabrikam", branding.AppName);
        Assert.Equal("", branding.Subtitle);
        Assert.Equal("rocket", branding.Icon);
        // Without its own colors the drawn icon takes the primary.
        Assert.Equal("#1e3a8a", branding.IconBackground);
        Assert.Equal("#ffffff", branding.IconForeground);
        Assert.False(branding.UsesDefaultIcon);
        Assert.Contains(":root {\n  --primary: #1e3a8a;", branding.ThemeCss);
        Assert.Contains("--primary-foreground: #ffffff;", branding.ThemeCss);
        Assert.Contains("--radius: 0.25rem;", branding.ThemeCss);
        // Without a dark primary the light one is used in dark mode too, lightened until it reads on the dark page.
        Assert.Contains(".dark {\n  --primary: #", branding.ThemeCss);
        Assert.DoesNotContain(".dark {\n  --primary: #1e3a8a;", branding.ThemeCss);

        var plain = InstanceBrandingService.Compose(configured, new InstanceBranding { Subtitle = " " });
        Assert.Equal("Configured", plain.AppName);
        Assert.Equal("Configured subtitle", plain.Subtitle);
        Assert.NotEqual(branding.Version, plain.Version);
    }

    [Theory]
    [InlineData(nameof(InstanceBranding.Icon), "no-such-icon")]
    [InlineData(nameof(InstanceBranding.PrimaryColor), "red")]
    [InlineData(nameof(InstanceBranding.IconBackground), "#12345")]
    [InlineData(nameof(InstanceBranding.Favicon), "//example.com/icon.svg")]
    [InlineData(nameof(InstanceBranding.Favicon), "http://example.com/icon.svg")]
    [InlineData(nameof(InstanceBranding.ThemeVariables), "body { color: red; }")]
    public void Invalid_settings_point_at_their_field(string field, string value)
    {
        var settings = new InstanceBranding();
        typeof(InstanceBranding).GetProperty(field)!.SetValue(settings, value);
        var error = Assert.Throws<FieldValidationException>(() => InstanceBrandingService.Validate(settings, new AnyIcon()));
        Assert.Equal(field, error.FieldName);
        Assert.Contains("DF040", error.Message);
    }

    [Fact]
    public void Valid_settings_are_trimmed()
    {
        var clean = InstanceBrandingService.Validate(new InstanceBranding
        {
            AppName = "  Fabrikam ", Subtitle = "", Icon = "Rocket", PrimaryColor = "#1E3A8A", Favicon = "/brand/icon.svg",
        }, new AnyIcon());
        Assert.Equal("Fabrikam", clean.AppName);
        Assert.Null(clean.Subtitle);
        Assert.Equal("rocket", clean.Icon);
        Assert.Equal("#1e3a8a", clean.PrimaryColor);
        Assert.Equal("/brand/icon.svg", clean.Favicon);
        Assert.NotNull(InstanceBrandingService.Validate(new InstanceBranding { Favicon = "https://cdn.example.com/icon.png" }, new AnyIcon()).Favicon);
    }

    [Fact]
    public void Lucide_catalog_knows_the_icons()
    {
        IIconCatalog icons = new LucideIconCatalog();
        Assert.True(icons.Exists("rocket"));
        Assert.False(icons.Exists("no-such-icon"));
    }

    [Fact]
    public async Task Settings_are_saved_in_the_control_plane_and_applied()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, TimeProvider.System, typeof(Customer).Assembly);
        await PlatformServices.StartAsync(provider);
        var branding = provider.GetRequiredService<InstanceBrandingService>();
        Assert.Equal("DotFoundry", branding.Current.AppName);
        Assert.True(branding.Current.UsesDefaultIcon);

        await branding.SaveAsync(new InstanceBranding { AppName = "Fabrikam", Icon = "rocket", PrimaryColor = "#1e3a8a" });
        Assert.Equal("Fabrikam", (await branding.ReadAsync()).AppName);
        Assert.Equal("Fabrikam", branding.Current.AppName);
        Assert.Equal("rocket", branding.Current.Icon);
        Assert.Contains("--primary: #1e3a8a;", branding.Current.ThemeCss);

        await Assert.ThrowsAsync<FieldValidationException>(() => branding.SaveAsync(new InstanceBranding { PrimaryColor = "blue" }));
        Assert.Equal("Fabrikam", branding.Current.AppName);

        await branding.ResetAsync();
        Assert.Equal("DotFoundry", branding.Current.AppName);
        Assert.Null(branding.Current.ThemeCss);
    }
}
