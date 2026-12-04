using System.Net;
using BlazorBlueprint.Icons.Lucide.Data;
using DotFoundry.UI.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace DotFoundry.UI.Branding;

/// <summary>
/// El icono de la pestaña (25/11/2026). Por defecto, <c>/favicon.svg</c> se dibuja con el icono de Lucide de la marca
/// (<see cref="BrandingOptions.Icon"/>) en el color del tema sobre un cuadrado redondeado, el mismo que la cabecera; las
/// versiones en mapa de bits (<c>favicon.ico</c>, <c>apple-touch-icon.png</c>)
/// van ya hechas en <c>wwwroot/favicon</c> con el icono por defecto. Quien vende su app pone su propio archivo en
/// <see cref="BrandingOptions.Favicon"/> (y, si quiere, <see cref="BrandingOptions.AppleTouchIcon"/>) y se usa ese.
/// </summary>
public static class Favicon
{
    /// <summary>Dónde están las versiones en mapa de bits del icono por defecto (recursos estáticos de DotFoundry.UI).</summary>
    public const string StaticFolder = "/_content/DotFoundry.UI/favicon/";

    /// <summary>
    /// El SVG del icono: <paramref name="icon"/> (nombre de Lucide; si no existe, <c>anvil</c>) en
    /// <paramref name="foreground"/> sobre un cuadrado de <paramref name="background"/>. Con <paramref name="rounded"/> las
    /// esquinas van redondeadas (pestaña); sin él, el cuadrado entero (el sistema lo recorta, como en iOS).
    /// </summary>
    public static string Svg(string? icon, string background, string foreground, bool rounded = true)
    {
        var body = LucideIconData.GetIcon(icon ?? "") ?? LucideIconData.GetIcon(BrandingOptions.DefaultIcon) ?? "";
        // Los iconos de Lucide dibujan con currentColor: el color va en el grupo que los envuelve.
        var radius = rounded ? " rx=\"7\"" : "";
        return $"""
            <svg xmlns="http://www.w3.org/2000/svg" width="32" height="32" viewBox="0 0 32 32">
            <rect width="32" height="32"{radius} fill="{Attribute(background)}"/>
            <svg x="5" y="5" width="22" height="22" viewBox="0 0 24 24" color="{Attribute(foreground)}" fill="none">{body}</svg>
            </svg>
            """;
    }

    /// <summary><c>/favicon.svg</c> (dibujado), y <c>/favicon.ico</c> y <c>/apple-touch-icon.png</c>, que piden los navegadores por su cuenta.</summary>
    public static IEndpointRouteBuilder MapDotFoundryFavicon(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/favicon.svg", (HttpContext http, IOptions<BrandingOptions> options) =>
        {
            var branding = options.Value;
            if (branding.Favicon is { Length: > 0 } own) return Results.Redirect(own);
            http.Response.Headers.CacheControl = "public, max-age=86400";
            return Results.Text(Svg(branding.Icon, branding.IconBackground, branding.IconForeground), "image/svg+xml");
        }).AllowAnonymous();
        // Con un icono dibujado distinto del de DotFoundry no valen los mapas de bits hechos: el .ico pasa al SVG y no hay
        // icono de iOS salvo el que se configure.
        endpoints.MapGet("/favicon.ico", (IOptions<BrandingOptions> options) =>
        {
            var branding = options.Value;
            if (branding.Favicon is { Length: > 0 } own) return Results.Redirect(own);
            return Results.Redirect(branding.UsesDefaultIcon ? StaticFolder + "favicon.ico" : "/favicon.svg");
        }).AllowAnonymous();
        endpoints.MapGet("/apple-touch-icon.png", (IOptions<BrandingOptions> options) =>
        {
            var branding = options.Value;
            if (branding.AppleTouchIcon is { Length: > 0 } own) return Results.Redirect(own);
            return branding.UsesDefaultIcon ? Results.Redirect(StaticFolder + "apple-touch-icon.png") : Results.NotFound();
        }).AllowAnonymous();
        return endpoints;
    }

    private static string Attribute(string value) => WebUtility.HtmlEncode(value);
}
