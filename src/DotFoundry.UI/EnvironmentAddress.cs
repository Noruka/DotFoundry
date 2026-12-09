using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Runtime.Environments;
using DotFoundry.Security.Endpoints;

namespace DotFoundry.UI;

/// <summary>
/// Tenant and environment in the URL: every page of an environment lives under <c>/{customer}/{environment}/…</c>
/// (<c>/default/production/customers/C0001</c>), so a link says which data it leads to and two tabs can have different
/// environments. The prefix is the application base (<c>&lt;base href="/default/production/"&gt;</c> in App.razor): the
/// Blazor router sees the usual route (<c>customers/C0001</c>) and the URLs from <see cref="PageRoutes"/> are relative
/// to that base. Only the account pages (<c>/account/login</c>…, <see cref="PlatformPageAttribute"/>) have no prefix;
/// the administration screens are normal environment pages (<c>/default/production/users</c>). An environment URL
/// without a prefix (a saved link, <c>/customers</c>) redirects to the same page under the last environment used, which
/// the <see cref="SessionEndpoints.EnvironmentCookie"/> cookie remembers. The admin center is the control plane and
/// lives under <c>/admin</c> (<see cref="AdminCenter.PathSegment"/>, a reserved customer code): its pages are
/// <c>/admin/environments</c>, <c>/admin/organizations</c>… and opening it does not change the remembered environment.
/// </summary>
public static class EnvironmentAddress
{
    /// <summary>Where the request stores the environment from its URL (<see cref="EnvironmentRuntime"/>).</summary>
    public const string ItemKey = "dotfoundry:address-environment";

    /// <summary>
    /// Segments after the prefix that are not pages: the Blazor circuit, its scripts and library assets.
    /// </summary>
    private static readonly string[] Served = ["_blazor", "_framework", "_content"];

    /// <summary>An environment's prefix, without a trailing slash: <c>/default/production</c>.</summary>
    public static string Prefix(IEnvironmentDescriptor environment)
        => environment.IsControlPlane ? AdminPrefix : $"/{Uri.EscapeDataString(environment.CustomerCode)}/{Uri.EscapeDataString(environment.Name)}";

    /// <summary>The admin center prefix: <c>/admin</c>.</summary>
    public const string AdminPrefix = "/" + AdminCenter.PathSegment;

    /// <summary>The URL of an admin center page: <c>/admin/environments</c>.</summary>
    public static string Admin(string page = "") => AdminPrefix + "/" + page;

    /// <summary>The application base: the prefix with a trailing slash, or <c>/</c> outside an environment.</summary>
    public static string BaseHref(EnvironmentRuntime? environment) => environment is null ? "/" : Prefix(environment) + "/";

    /// <summary>An environment's home URL (its Role Center).</summary>
    public static string Home(IEnvironmentDescriptor environment) => Prefix(environment) + "/";

    /// <summary>A customer environment by tenant and name; the control plane has no URL.</summary>
    public static EnvironmentRuntime? Find(EnvironmentRegistry registry, string tenant, string environment)
        => registry.Find(environment) is { IsControlPlane: false } runtime && string.Equals(runtime.CustomerCode, tenant, StringComparison.OrdinalIgnoreCase)
            ? runtime
            : null;

    /// <summary>The environment from the request URL, or null if it has no prefix.</summary>
    public static EnvironmentRuntime? FromRequest(HttpContext? http) => http?.Items[ItemKey] as EnvironmentRuntime;

    /// <summary>
    /// Which environment a URL without a prefix leads to: the cookie's if it belongs to a customer (wherever it runs),
    /// otherwise the default; null if there is none.
    /// </summary>
    public static IEnvironmentDescriptor? Remembered(EnvironmentRegistry registry, string? cookie)
        => registry.Describe(cookie) is { IsControlPlane: false } remembered ? remembered
            : registry.Default is { IsControlPlane: false } fallback ? fallback
            : registry.All.FirstOrDefault(e => e.Type == DotFoundry.ControlPlane.EnvironmentType.Production) ?? registry.All.FirstOrDefault();

    /// <summary>
    /// Before routing: recognizes the <c>/{tenant}/{environment}</c> prefix, stores it in the request and, for what is
    /// not a page (the circuit, scripts), strips it from the path so it finds its usual endpoint. Files
    /// (<c>files/{id}</c>) and the API have their own endpoint with the prefix.
    /// Opening a page of an environment remembers that environment in the cookie (the <c>/</c> home returns to it), and
    /// <c>?company=</c> opens that company: it is stored in its cookie and the request redirects to the URL without the
    /// parameter.
    /// </summary>
    public static IApplicationBuilder UseDotFoundryEnvironmentAddress(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        var path = http.Request.Path.Value ?? string.Empty;
        var segments = path.Split('/', 4);   // "", tenant, environment, rest
        if (segments.Length >= 2 && string.Equals(segments[1], AdminCenter.PathSegment, StringComparison.OrdinalIgnoreCase))
        {
            // The admin center: without a trailing slash, the Blazor base does not cover it.
            if (segments.Length == 2 && HttpMethods.IsGet(http.Request.Method))
            {
                await RedirectLocalAsync(http, http.Request.PathBase + AdminPrefix + "/" + http.Request.QueryString);
                return;
            }
            http.Items[ItemKey] = http.RequestServices.GetRequiredService<EnvironmentRegistry>().ControlPlane;
            var rest = path[AdminPrefix.Length..] is { Length: > 0 } tail ? tail : "/";
            var first = rest.Split('/', 3)[1];
            if (Served.Contains(first, StringComparer.Ordinal))
                http.Request.Path = new PathString(rest);
        }
        else if (segments.Length >= 3 && segments[1].Length > 0 && segments[2].Length > 0
            && Find(http.RequestServices.GetRequiredService<EnvironmentRegistry>(), Uri.UnescapeDataString(segments[1]), Uri.UnescapeDataString(segments[2])) is { } runtime)
        {
            http.Items[ItemKey] = runtime;
            var rest = segments.Length > 3 ? "/" + segments[3] : "/";
            var first = rest.Split('/', 3)[1];
            if (Served.Contains(first, StringComparer.Ordinal))
                http.Request.Path = new PathString(rest);
            else if (HttpMethods.IsGet(http.Request.Method) && first is not ("api" or "files" or "embed" or "_feed" or "_debug"))
            {
                var options = SessionEndpoints.CookieOptions(http);
                var company = http.Request.Query["company"].ToString();
                if (!string.Equals(http.Request.Cookies[SessionEndpoints.EnvironmentCookie], runtime.Name, StringComparison.Ordinal))
                {
                    http.Response.Cookies.Append(SessionEndpoints.EnvironmentCookie, runtime.Name, options);
                    // Another environment has other companies: the cookie's company no longer applies unless the URL
                    // brings one.
                    if (company.Length == 0) http.Response.Cookies.Delete(SessionEndpoints.CompanyCookie);
                }
                if (company.Length > 0)
                {
                    http.Response.Cookies.Append(SessionEndpoints.CompanyCookie, company, options);
                    var query = QueryHelpers.ParseQuery(http.Request.QueryString.Value);
                    query.Remove("company");
                    var builder = new QueryBuilder(query.SelectMany(q => q.Value.Select(v => KeyValuePair.Create(q.Key, v ?? string.Empty))));
                    await RedirectLocalAsync(http, http.Request.PathBase + http.Request.Path + builder.ToQueryString());
                    return;
                }
            }
        }
        await next(http);
    });

    /// <summary>
    /// After routing: an environment page requested without a prefix (<c>/</c>, <c>/customers</c>, <c>/page/…</c>)
    /// redirects to the same page under the remembered environment, with its query. Platform and account pages stay put.
    /// </summary>
    public static IApplicationBuilder UseDotFoundryLegacyAddresses(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        if (FromRequest(http) is null && (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method))
            && http.GetEndpoint()?.Metadata.GetMetadata<ComponentTypeMetadata>()?.Type is { } page && IsEnvironmentPage(page)
            && Remembered(http.RequestServices.GetRequiredService<EnvironmentRegistry>(), http.Request.Cookies[SessionEndpoints.EnvironmentCookie]) is { } target)
        {
            var path = http.Request.Path.Value is { Length: > 1 } value ? value : "/";
            await RedirectLocalAsync(http, Prefix(target) + path + http.Request.QueryString);
            return;
        }
        await next(http);
    });

    /// <summary>Redirects within this host only; a target that is not a local path goes to the home page.</summary>
    private static Task RedirectLocalAsync(HttpContext http, string target)
        => Results.LocalRedirect(SecurityEndpoints.Local(target)).ExecuteAsync(http);

    /// <summary>Whether a page belongs to an environment (has a prefix) or to the platform (account pages).</summary>
    public static bool IsEnvironmentPage(Type page)
        => !page.IsDefined(typeof(PlatformPageAttribute), inherit: true);
}

/// <summary>
/// A platform page, not an environment page: the account pages (sign-in, access denied). Served without the
/// <c>/{tenant}/{environment}</c> prefix (see <see cref="EnvironmentAddress"/>).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true)]
public sealed class PlatformPageAttribute : Attribute;
