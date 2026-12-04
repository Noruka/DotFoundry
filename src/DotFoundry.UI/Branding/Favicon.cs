using System.Net;
using BlazorBlueprint.Icons.Lucide.Data;
using DotFoundry.Runtime.Branding;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DotFoundry.UI.Branding;

/// <summary>
/// The browser tab icon and the instance theme. By default, <c>/favicon.svg</c> is drawn with the brand's Lucide icon
/// (<see cref="EffectiveBranding.Icon"/>) in the theme color on a rounded square, the same as the header; the bitmap
/// versions (<c>favicon.ico</c>, <c>apple-touch-icon.png</c>) ship prebuilt in <c>wwwroot/favicon</c> with the default
/// icon. A white-label app puts its own file in <see cref="EffectiveBranding.Favicon"/> (and, optionally,
/// <see cref="EffectiveBranding.AppleTouchIcon"/>) and that one is used. <c>/branding/theme.css</c> carries the theme
/// variables set in the Admin center.
/// </summary>
public static class Favicon
{
    /// <summary>Where the bitmap versions of the default icon are (DotFoundry.UI static assets).</summary>
    public const string StaticFolder = "/_content/DotFoundry.UI/favicon/";

    /// <summary>The stylesheet with the Admin center theme variables, loaded after <c>theme.css</c>.</summary>
    public const string ThemePath = "/branding/theme.css";

    /// <summary>
    /// The icon SVG: <paramref name="icon"/> (Lucide name; if it does not exist, <c>anvil</c>) in
    /// <paramref name="foreground"/> on a <paramref name="background"/> square. With <paramref name="rounded"/> the
    /// corners are rounded (browser tab); without it, the full square (the OS crops it, as on iOS).
    /// </summary>
    public static string Svg(string? icon, string background, string foreground, bool rounded = true)
    {
        var body = LucideIconData.GetIcon(icon ?? "") ?? LucideIconData.GetIcon(BrandingOptions.DefaultIcon) ?? "";
        // Lucide icons draw with currentColor: the color goes on the wrapping group.
        var radius = rounded ? " rx=\"7\"" : "";
        return $"""
            <svg xmlns="http://www.w3.org/2000/svg" width="32" height="32" viewBox="0 0 32 32">
            <rect width="32" height="32"{radius} fill="{Attribute(background)}"/>
            <svg x="5" y="5" width="22" height="22" viewBox="0 0 24 24" color="{Attribute(foreground)}" fill="none">{body}</svg>
            </svg>
            """;
    }

    /// <summary>
    /// <c>/favicon.svg</c> (drawn), plus <c>/favicon.ico</c> and <c>/apple-touch-icon.png</c>, which browsers request
    /// on their own, and the theme stylesheet. The page links carry <see cref="EffectiveBranding.Version"/>, so a
    /// versioned request can be cached for long and an unversioned one is checked again soon.
    /// </summary>
    public static IEndpointRouteBuilder MapDotFoundryFavicon(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/favicon.svg", (HttpContext http, InstanceBrandingService service) =>
        {
            var branding = service.Current;
            if (branding.Favicon is { Length: > 0 } own) return Results.Redirect(own);
            Cache(http);
            return Results.Text(Svg(branding.Icon, branding.IconBackground, branding.IconForeground), "image/svg+xml");
        }).AllowAnonymous();
        endpoints.MapGet(ThemePath, (HttpContext http, InstanceBrandingService service) =>
        {
            Cache(http);
            return Results.Text(service.Current.ThemeCss ?? "", "text/css");
        }).AllowAnonymous();
        // With a drawn icon other than DotFoundry's, the prebuilt bitmaps do not match: the .ico redirects to the SVG
        // and
        // there is no iOS icon unless one is configured.
        endpoints.MapGet("/favicon.ico", (InstanceBrandingService service) =>
        {
            var branding = service.Current;
            if (branding.Favicon is { Length: > 0 } own) return Results.Redirect(own);
            return Results.Redirect(branding.UsesDefaultIcon ? StaticFolder + "favicon.ico" : "/favicon.svg");
        }).AllowAnonymous();
        endpoints.MapGet("/apple-touch-icon.png", (InstanceBrandingService service) =>
        {
            var branding = service.Current;
            if (branding.AppleTouchIcon is { Length: > 0 } own) return Results.Redirect(own);
            return branding.UsesDefaultIcon ? Results.Redirect(StaticFolder + "apple-touch-icon.png") : Results.NotFound();
        }).AllowAnonymous();
        return endpoints;
    }

    private static void Cache(HttpContext http)
        => http.Response.Headers.CacheControl = http.Request.Query.ContainsKey("v") ? "public, max-age=31536000, immutable" : "public, max-age=300";

    private static string Attribute(string value) => WebUtility.HtmlEncode(value);
}
