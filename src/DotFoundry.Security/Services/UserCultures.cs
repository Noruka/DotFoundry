using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StringWithQualityHeaderValue = Microsoft.Net.Http.Headers.StringWithQualityHeaderValue;
using DotFoundry.Globalization;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// Idioma y región de cada usuario (punto 17 del plan SaaS, 15/10/2026): el
/// idioma traduce la interfaz (<see cref="CultureInfo.CurrentUICulture"/>, <see cref="Translations"/>) y la región da el
/// formato de fechas, números y moneda (<see cref="CultureInfo.CurrentCulture"/>). Se guardan en el usuario
/// (<see cref="AppUser.Language"/>, <see cref="AppUser.Region"/>) y viajan en la cookie de cultura de ASP.NET Core, que se
/// escribe al iniciar sesión y al cambiarlos (<see cref="Path"/>); el circuito de Blazor toma la cultura de la petición
/// que lo abre. Sin cookie manda el navegador (<c>Accept-Language</c>, ver <see cref="FromBrowser"/>) y, si no pide ningún
/// idioma admitido, <c>DotFoundry:Culture</c> (por defecto <c>en-US</c>; Shiruka, 17/10/2026).
/// </summary>
public static class UserCultures
{
    /// <summary>Recarga completa a esta dirección para aplicar el idioma y la región guardados del usuario (un circuito no escribe cookies).</summary>
    public const string Path = "/account/culture";

    /// <summary>Los idiomas de la interfaz: los que trae la plataforma traducidos.</summary>
    public static IReadOnlyList<string> Languages => Translations.PlatformLanguages;

    /// <summary>Las regiones (formatos) que se ofrecen; cada una con el formato de su país.</summary>
    public static readonly IReadOnlyList<string> Regions =
    [
        "en-US", "en-GB", "en-IE", "en-AU", "en-CA",
        "es-ES", "es-MX", "es-AR", "es-CO", "es-CL", "es-US",
        "ca-ES", "eu-ES", "gl-ES", "pt-PT", "pt-BR", "fr-FR", "de-DE", "it-IT", "nl-NL",
    ];

    /// <summary>La región por defecto de un idioma (la del primer país de la lista con ese idioma).</summary>
    public static string RegionFor(string language)
        => Regions.FirstOrDefault(r => r.StartsWith(language + "-", StringComparison.OrdinalIgnoreCase)) ?? "en-US";

    /// <summary>El nombre de una región para el selector, en su propio idioma («español (España)»).</summary>
    public static string RegionName(string region) => CultureInfo.GetCultureInfo(region).NativeName;

    /// <summary>El nombre de un idioma para el selector, en su propio idioma («English», «español»).</summary>
    public static string LanguageName(string language)
    {
        var name = CultureInfo.GetCultureInfo(language).NativeName;
        return name.Length > 0 ? char.ToUpper(name[0], CultureInfo.GetCultureInfo(language)) + name[1..] : language;
    }

    /// <summary>Idioma admitido o null.</summary>
    public static string? Language(string? language)
        => Languages.FirstOrDefault(l => string.Equals(l, language, StringComparison.OrdinalIgnoreCase));

    /// <summary>Región admitida o null.</summary>
    public static string? Region(string? region)
        => Regions.FirstOrDefault(r => string.Equals(r, region, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Escribe la cookie de cultura con el idioma y la región del usuario, o la quita si no tiene ninguno (entonces
    /// manda el navegador). Lo llaman el inicio de sesión y <see cref="Path"/>.
    /// </summary>
    public static void Apply(HttpContext http, AppUser user)
    {
        var language = Language(user.Language);
        var region = Region(user.Region);
        if (language is null && region is null)
        {
            http.Response.Cookies.Delete(CookieRequestCultureProvider.DefaultCookieName);
            return;
        }
        language ??= Language(CultureInfo.GetCultureInfo(region!).TwoLetterISOLanguageName) ?? "en";
        region ??= RegionFor(language);
        http.Response.Cookies.Append(CookieRequestCultureProvider.DefaultCookieName,
            CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(region, language)),
            new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1), IsEssential = true, HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = http.Request.IsHttps });
    }

    /// <summary>
    /// El idioma y la región que pide el navegador en <c>Accept-Language</c>, o null si no pide ningún idioma admitido.
    /// Se recorren todos los valores por calidad (no solo los tres primeros, como hace ASP.NET Core) y gana el primero
    /// cuyo idioma tenga traducción, también por su cultura neutra (<c>es-AR</c> da <c>es</c>). La región es la del
    /// navegador si está en <see cref="Regions"/> y, si no, la del idioma (<see cref="RegionFor"/>): un navegador en
    /// francés no deja la interfaz en inglés con formatos franceses, cae entero a <c>DotFoundry:Culture</c>.
    /// </summary>
    public static (string Region, string Language)? FromBrowser(string? acceptLanguage)
    {
        if (string.IsNullOrWhiteSpace(acceptLanguage)
            || !StringWithQualityHeaderValue.TryParseList([acceptLanguage], out var values))
            return null;
        foreach (var value in values.Where(v => v.Quality is not 0).OrderByDescending(v => v.Quality ?? 1))
        {
            CultureInfo culture;
            try { culture = CultureInfo.GetCultureInfo(value.Value.ToString()); }
            catch (CultureNotFoundException) { continue; }
            if (Language(culture.TwoLetterISOLanguageName) is not { } language) continue;
            return (Region(culture.Name) ?? RegionFor(language), language);
        }
        return null;
    }

    /// <summary>El navegador como proveedor de cultura: solo devuelve lo admitido (<see cref="FromBrowser"/>).</summary>
    private sealed class BrowserRequestCultureProvider : RequestCultureProvider
    {
        public override Task<ProviderCultureResult?> DetermineProviderCultureResult(HttpContext httpContext)
            => FromBrowser(httpContext.Request.Headers.AcceptLanguage.ToString()) is { } browser
                ? Task.FromResult<ProviderCultureResult?>(new ProviderCultureResult(browser.Region, browser.Language))
                : NullProviderCultureResult;
    }

    /// <summary>
    /// La cultura de cada petición: la cookie del usuario, el navegador (<see cref="FromBrowser"/>) y, por último,
    /// <c>DotFoundry:Culture</c> (por defecto <c>en-US</c>). Va antes del enrutado, para que las pantallas de cuenta y el
    /// circuito ya la tengan.
    /// </summary>
    public static IApplicationBuilder UseDotFoundryLocalization(this IApplicationBuilder app)
    {
        var configuration = app.ApplicationServices.GetRequiredService<IConfiguration>();
        var fallback = Region(configuration["DotFoundry:Culture"]) ?? "en-US";
        var defaultLanguage = Language(CultureInfo.GetCultureInfo(fallback).TwoLetterISOLanguageName) ?? "en";
        var options = new RequestLocalizationOptions
        {
            DefaultRequestCulture = new RequestCulture(fallback, defaultLanguage),
            SupportedCultures = [.. Regions.Select(CultureInfo.GetCultureInfo)],
            SupportedUICultures = [.. Languages.Select(CultureInfo.GetCultureInfo)],
        };
        options.RequestCultureProviders = [new CookieRequestCultureProvider(), new BrowserRequestCultureProvider()];
        return app.UseRequestLocalization(options);
    }
}
