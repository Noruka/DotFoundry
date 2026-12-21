using System.Security.Cryptography;
using System.Text;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Branding;

/// <summary>
/// The branding in effect: the host's configuration (<see cref="BrandingOptions"/>) with what platform staff set in the
/// Admin center (<see cref="InstanceBranding"/>) on top.
/// </summary>
public sealed record EffectiveBranding(string AppName, string? Subtitle, string Icon, string? Favicon, string? AppleTouchIcon, string IconBackground,
    string IconForeground, string? ThemeCss)
{
    /// <summary>Whether the icon is DotFoundry's: only then do the prebuilt <c>.ico</c> and PNGs apply.</summary>
    public bool UsesDefaultIcon => string.Equals(Icon, BrandingOptions.DefaultIcon, StringComparison.OrdinalIgnoreCase)
        && string.Equals(IconBackground, BrandingOptions.DefaultIconBackground, StringComparison.OrdinalIgnoreCase)
        && string.Equals(IconForeground, BrandingOptions.DefaultIconForeground, StringComparison.OrdinalIgnoreCase);

    /// <summary>Changes whenever the icon or the theme changes: it goes in their addresses so browsers do not keep the old one.</summary>
    public string Version { get; } = Hash($"{Icon}|{Favicon}|{IconBackground}|{IconForeground}|{ThemeCss}");

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12];
}

/// <summary>Whether a built-in icon exists. The UI registers the catalog it draws; without it, the SDK's list of built-in icons.</summary>
public interface IIconCatalog
{
    bool Exists(string name);
}

internal sealed class BuiltInIcons : IIconCatalog
{
    public bool Exists(string name) => DotFoundry.Pages.Icon.IsBuiltIn(name);
}

/// <summary>
/// The instance branding: reads and saves the Admin center settings in the control plane and gives the branding in
/// effect to the shell, the tab icon and the theme stylesheet. Cached in memory and read again every minute, so other
/// replicas of the host pick up a change too. Singleton.
/// </summary>
public sealed class InstanceBrandingService(EnvironmentRegistry registry, IServiceScopeFactory scopes, IOptionsMonitor<BrandingOptions> options, IIconCatalog icons,
    ILogger<InstanceBrandingService> logger)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);

    private volatile Snapshot? _snapshot;

    private sealed record Snapshot(InstanceBranding? Settings, BrandingOptions Options, EffectiveBranding Branding, DateTime ReadAt);

    /// <summary>The branding in effect.</summary>
    public EffectiveBranding Current
    {
        get
        {
            var snapshot = _snapshot;
            var configured = options.CurrentValue;
            if (snapshot is not null && DateTime.UtcNow - snapshot.ReadAt < Lifetime)
                return ReferenceEquals(snapshot.Options, configured) ? snapshot.Branding : Compose(configured, snapshot.Settings);
            var settings = Load();
            snapshot = new Snapshot(settings, configured, Compose(configured, settings), DateTime.UtcNow);
            _snapshot = snapshot;
            return snapshot.Branding;
        }
    }

    /// <summary>The host's configuration, without the Admin center settings.</summary>
    public BrandingOptions Configured => options.CurrentValue;

    /// <summary>The Admin center settings (an empty row if never saved).</summary>
    public async Task<InstanceBranding> ReadAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = registry.ControlPlane.CreateScope(scopes);
        await using var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken);
        return await context.Set<InstanceBranding>().AsNoTracking().FirstOrDefaultAsync(cancellationToken) ?? new InstanceBranding();
    }

    /// <summary>Validates and saves the settings; empty values go back to the host's configuration.</summary>
    public async Task<InstanceBranding> SaveAsync(InstanceBranding input, CancellationToken cancellationToken = default)
    {
        var clean = Validate(input, icons);
        await using (var scope = registry.ControlPlane.CreateScope(scopes))
        await using (var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken))
        {
            var row = await context.Set<InstanceBranding>().FirstOrDefaultAsync(cancellationToken);
            if (row is null)
            {
                row = new InstanceBranding();
                context.Add(row);
            }
            row.AppName = clean.AppName;
            row.Subtitle = clean.Subtitle;
            row.HideSubtitle = clean.HideSubtitle;
            row.Icon = clean.Icon;
            row.Favicon = clean.Favicon;
            row.IconBackground = clean.IconBackground;
            row.IconForeground = clean.IconForeground;
            row.PrimaryColor = clean.PrimaryColor;
            row.PrimaryColorDark = clean.PrimaryColorDark;
            row.ThemeVariables = clean.ThemeVariables;
            await context.SaveChangesAsync(cancellationToken);
        }
        _snapshot = null;
        return clean;
    }

    /// <summary>Puts every setting back to the host's configuration.</summary>
    public Task ResetAsync(CancellationToken cancellationToken = default) => SaveAsync(new InstanceBranding(), cancellationToken);

    /// <summary>
    /// The branding in effect: each Admin center setting replaces the configured one. A primary color also colors the
    /// drawn icon unless the icon has its own colors.
    /// </summary>
    public static EffectiveBranding Compose(BrandingOptions configured, InstanceBranding? settings)
    {
        var primary = Blank(settings?.PrimaryColor);
        var subtitle = settings is { HideSubtitle: true } ? "" : Blank(settings?.Subtitle) ?? configured.Subtitle;
        var theme = ThemeVariableSet.Empty;
        if (settings is not null)
        {
            var light = new List<ThemeVariable>();
            var dark = new List<ThemeVariable>();
            if (primary is not null) light.AddRange(ThemeVariables.ForPrimary(primary));
            if ((Blank(settings.PrimaryColorDark) ?? primary) is { } darkPrimary) dark.AddRange(ThemeVariables.ForPrimary(darkPrimary, dark: true));
            try
            {
                var pasted = ThemeVariables.Parse(settings.ThemeVariables);
                light.AddRange(pasted.Light);
                dark.AddRange(pasted.Dark);
            }
            catch (BrandingException)
            {
                // Saved values were validated; a stored value that no longer parses only loses its pasted variables.
            }
            theme = new ThemeVariableSet(light, dark);
        }
        return new EffectiveBranding(
            Blank(settings?.AppName) ?? configured.AppName,
            subtitle,
            Blank(settings?.Icon) ?? configured.Icon,
            Blank(settings?.Favicon) ?? Blank(configured.Favicon),
            Blank(configured.AppleTouchIcon),
            Blank(settings?.IconBackground) ?? primary ?? configured.IconBackground,
            Blank(settings?.IconForeground) ?? (primary is not null ? ThemeVariables.Foreground(primary) : configured.IconForeground),
            theme.IsEmpty ? null : ThemeVariables.Css(theme));
    }

    /// <summary>The settings trimmed and checked; throws <see cref="FieldValidationException"/> with DF0400 or DF0401.</summary>
    public static InstanceBranding Validate(InstanceBranding input, IIconCatalog icons)
    {
        var icon = Blank(input.Icon)?.ToLowerInvariant();
        if (icon is not null && !icons.Exists(icon))
            throw Field(nameof(InstanceBranding.Icon), T("'{0}' is not a Lucide icon. Look up the name at lucide.dev/icons.", icon), BrandingErrors.InvalidBranding);
        var favicon = Blank(input.Favicon);
        if (favicon is not null && !IsFileAddress(favicon))
            throw Field(nameof(InstanceBranding.Favicon), T("Write the address of a file in the host (starting with /) or a full https address."), BrandingErrors.InvalidBranding);
        foreach (var (name, value) in new[]
                 {
                     (nameof(InstanceBranding.IconBackground), input.IconBackground), (nameof(InstanceBranding.IconForeground), input.IconForeground),
                     (nameof(InstanceBranding.PrimaryColor), input.PrimaryColor), (nameof(InstanceBranding.PrimaryColorDark), input.PrimaryColorDark),
                 })
        {
            if (Blank(value) is { } color && !ThemeVariables.IsHexColor(color))
                throw Field(name, T("'{0}' is not a color in #rrggbb format.", color), BrandingErrors.InvalidBranding);
        }
        try
        {
            ThemeVariables.Parse(input.ThemeVariables);
        }
        catch (BrandingException ex)
        {
            throw new FieldValidationException(nameof(InstanceBranding.ThemeVariables), ex.Message);
        }
        return new InstanceBranding
        {
            AppName = Blank(input.AppName), Subtitle = Blank(input.Subtitle), HideSubtitle = input.HideSubtitle, Icon = icon, Favicon = favicon,
            IconBackground = Blank(input.IconBackground)?.ToLowerInvariant(), IconForeground = Blank(input.IconForeground)?.ToLowerInvariant(),
            PrimaryColor = Blank(input.PrimaryColor)?.ToLowerInvariant(), PrimaryColorDark = Blank(input.PrimaryColorDark)?.ToLowerInvariant(),
            ThemeVariables = string.IsNullOrWhiteSpace(input.ThemeVariables) ? null : input.ThemeVariables.Trim(),
        };
    }

    /// <summary>A file in the host (<c>/brand/icon.svg</c>, not <c>//other-site</c>) or an https address.</summary>
    private static bool IsFileAddress(string address)
        => address.StartsWith('/') && !address.StartsWith("//", StringComparison.Ordinal) && !address.Contains('\\')
            || Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    private InstanceBranding? Load()
    {
        try
        {
            using var scope = registry.ControlPlane.CreateScope(scopes);
            using var context = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContext();
            return context.Set<InstanceBranding>().AsNoTracking().FirstOrDefault();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Before the control plane is ready (startup, tests without a database) the configuration alone applies.
            logger.LogDebug(ex, "The instance branding could not be read; using the host configuration.");
            return null;
        }
    }

    private static FieldValidationException Field(string field, string message, string code) => new(field, $"{message} ({code})");

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>Registration of the instance branding.</summary>
public static class BrandingServiceCollectionExtensions
{
    /// <summary>
    /// The host configuration (<c>DotFoundry:Branding</c>) with the Admin center settings on top, for the shell, the tab
    /// icon and the theme. Without a UI only the format of icon names is checked.
    /// </summary>
    public static IServiceCollection AddDotFoundryBranding(this IServiceCollection services)
    {
        // Bound only when there is a configuration: the extension test kit has none.
        services.AddOptions<BrandingOptions>().Configure<IServiceProvider>((options, provider) =>
            provider.GetService<Microsoft.Extensions.Configuration.IConfiguration>()?.GetSection(BrandingOptions.Section).Bind(options));
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<IIconCatalog, BuiltInIcons>(services);
        services.AddSingleton<InstanceBrandingService>();
        services.AddTableSource<Platform.PlatformBranding, Platform.PlatformBrandingSource>();
        return services;
    }
}
