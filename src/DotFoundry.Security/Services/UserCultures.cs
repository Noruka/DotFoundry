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
/// Each user's language and region: the language translates the UI (<see cref="CultureInfo.CurrentUICulture"/>,
/// <see cref="Translations"/>) and the region sets the format of dates, numbers and currency
/// (<see cref="CultureInfo.CurrentCulture"/>). They are stored on the user (<see cref="AppUser.Language"/>,
/// <see cref="AppUser.Region"/>) and travel in the ASP.NET Core culture cookie, which is written at sign-in and when they
/// change (<see cref="Path"/>); the Blazor circuit takes the culture of the request that opens it. Without a cookie the
/// browser decides (<c>Accept-Language</c>, see <see cref="FromBrowser"/>) and, if it asks for no supported language,
/// <c>DotFoundry:Culture</c> (default <c>en-US</c>).
/// </summary>
public static class UserCultures
{
    /// <summary>
    /// Full reload to this address to apply the user's saved language and region (a circuit cannot write cookies).
    /// </summary>
    public const string Path = "/account/culture";

    /// <summary>The UI languages: the ones the platform ships translated.</summary>
    public static IReadOnlyList<string> Languages => Translations.PlatformLanguages;

    /// <summary>The regions (formats) offered; each with its country's format.</summary>
    public static readonly IReadOnlyList<string> Regions =
    [
        "en-US", "en-GB", "en-IE", "en-AU", "en-CA",
        "es-ES", "es-MX", "es-AR", "es-CO", "es-CL", "es-US",
        "ca-ES", "eu-ES", "gl-ES", "pt-PT", "pt-BR", "fr-FR", "de-DE", "it-IT", "nl-NL",
    ];

    /// <summary>The default region of a language (the first country in the list with that language).</summary>
    public static string RegionFor(string language)
        => Regions.FirstOrDefault(r => r.StartsWith(language + "-", StringComparison.OrdinalIgnoreCase)) ?? "en-US";

    /// <summary>A region's name for the picker, in its own language ("español (España)").</summary>
    public static string RegionName(string region) => CultureInfo.GetCultureInfo(region).NativeName;

    /// <summary>A language's name for the picker, in its own language ("English", "español").</summary>
    public static string LanguageName(string language)
    {
        var name = CultureInfo.GetCultureInfo(language).NativeName;
        return name.Length > 0 ? char.ToUpper(name[0], CultureInfo.GetCultureInfo(language)) + name[1..] : language;
    }

    /// <summary>Supported language, or null.</summary>
    public static string? Language(string? language)
        => Languages.FirstOrDefault(l => string.Equals(l, language, StringComparison.OrdinalIgnoreCase));

    /// <summary>Supported region, or null.</summary>
    public static string? Region(string? region)
        => Regions.FirstOrDefault(r => string.Equals(r, region, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Writes the culture cookie with the user's language and region, or removes it if they have neither (then the
    /// browser decides). Called by sign-in and <see cref="Path"/>.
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
    /// The language and region the browser asks for in <c>Accept-Language</c>, or null if it asks for no supported
    /// language. All values are walked by quality (not just the first three, as ASP.NET Core does) and the first whose
    /// language has a translation wins, also through its neutral culture (<c>es-AR</c> gives <c>es</c>). The region is
    /// the browser's if it is in <see cref="Regions"/>, otherwise the language's (<see cref="RegionFor"/>): a French
    /// browser does not get an English UI with French formats; it falls back entirely to <c>DotFoundry:Culture</c>.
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

    /// <summary>The browser as a culture provider: only returns supported values (<see cref="FromBrowser"/>).</summary>
    private sealed class BrowserRequestCultureProvider : RequestCultureProvider
    {
        public override Task<ProviderCultureResult?> DetermineProviderCultureResult(HttpContext httpContext)
            => FromBrowser(httpContext.Request.Headers.AcceptLanguage.ToString()) is { } browser
                ? Task.FromResult<ProviderCultureResult?>(new ProviderCultureResult(browser.Region, browser.Language))
                : NullProviderCultureResult;
    }

    /// <summary>
    /// The culture of each request: the user's cookie, the browser (<see cref="FromBrowser"/>) and, finally,
    /// <c>DotFoundry:Culture</c> (default <c>en-US</c>). Goes before routing, so the account screens and the circuit
    /// already have it.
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
