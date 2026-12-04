using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.UI;

/// <summary>
/// Tenant y entorno en la dirección (punto 2, 15/10/2026): toda
/// página de un entorno vive bajo <c>/{cliente}/{entorno}/…</c> (<c>/default/production/customers/C0001</c>), así que un
/// enlace dice a qué datos lleva y dos pestañas pueden tener entornos distintos. El prefijo es la base de la aplicación
/// (<c>&lt;base href="/default/production/"&gt;</c> en App.razor): el enrutador de Blazor ve la misma ruta de siempre
/// (<c>customers/C0001</c>) y las direcciones de <see cref="PageRoutes"/> son relativas a esa base. Solo las de cuenta
/// (<c>/account/login</c>…, <see cref="PlatformPageAttribute"/>) no llevan prefijo; las pantallas de administración son
/// páginas normales del entorno desde el 15/10/2026 (<c>/default/production/users</c>). Una dirección
/// de entorno sin prefijo (un enlace guardado, <c>/customers</c>) redirige a la misma bajo el último entorno usado, que
/// recuerda la cookie <see cref="SessionEndpoints.EnvironmentCookie"/>. El centro de administración (26/11/2026) es el
/// plano de control y vive bajo <c>/admin</c> (<see cref="AdminCenter.PathSegment"/>, código de cliente reservado): sus
/// páginas son <c>/admin/environments</c>, <c>/admin/organizations</c>… y abrirlo no cambia el entorno recordado.
/// </summary>
public static class EnvironmentAddress
{
    /// <summary>Dónde deja la petición el entorno de su dirección (<see cref="EnvironmentRuntime"/>).</summary>
    public const string ItemKey = "dotfoundry:address-environment";

    /// <summary>Tramos que, detrás del prefijo, no son páginas: el circuito de Blazor, sus scripts y los recursos de las librerías.</summary>
    private static readonly string[] Served = ["_blazor", "_framework", "_content"];

    /// <summary>El prefijo de un entorno, sin barra final: <c>/default/production</c>.</summary>
    public static string Prefix(EnvironmentRuntime environment)
        => environment.IsControlPlane ? AdminPrefix : $"/{Uri.EscapeDataString(environment.CustomerCode)}/{Uri.EscapeDataString(environment.Name)}";

    /// <summary>El prefijo del centro de administración: <c>/admin</c>.</summary>
    public const string AdminPrefix = "/" + AdminCenter.PathSegment;

    /// <summary>La dirección de una página del centro de administración: <c>/admin/environments</c>.</summary>
    public static string Admin(string page = "") => AdminPrefix + "/" + page;

    /// <summary>La base de la aplicación: el prefijo con barra final, o <c>/</c> fuera de un entorno.</summary>
    public static string BaseHref(EnvironmentRuntime? environment) => environment is null ? "/" : Prefix(environment) + "/";

    /// <summary>La dirección de inicio de un entorno (su Role Center).</summary>
    public static string Home(EnvironmentRuntime environment) => Prefix(environment) + "/";

    /// <summary>Un entorno de cliente por su tenant y su nombre; el plano de control no tiene dirección.</summary>
    public static EnvironmentRuntime? Find(EnvironmentRegistry registry, string tenant, string environment)
        => registry.Find(environment) is { IsControlPlane: false } runtime && string.Equals(runtime.CustomerCode, tenant, StringComparison.OrdinalIgnoreCase)
            ? runtime
            : null;

    /// <summary>El entorno de la dirección de la petición, o null si no lleva prefijo.</summary>
    public static EnvironmentRuntime? FromRequest(HttpContext? http) => http?.Items[ItemKey] as EnvironmentRuntime;

    /// <summary>A qué entorno lleva una dirección sin prefijo: el de la cookie si es de un cliente, si no el por defecto; null si no hay ninguno.</summary>
    public static EnvironmentRuntime? Remembered(EnvironmentRegistry registry, string? cookie)
        => registry.Find(cookie) is { IsControlPlane: false } remembered ? remembered
            : registry.Default is { IsControlPlane: false } fallback ? fallback
            : null;

    /// <summary>
    /// Antes del enrutado: reconoce el prefijo <c>/{tenant}/{entorno}</c>, lo deja en la petición y, para lo que no es una
    /// página (el circuito, los scripts), lo quita de la ruta para que encuentre su endpoint de siempre. Los archivos
    /// (<c>files/{id}</c>) y la API tienen su propio endpoint con el prefijo.
    /// Abrir una página de un entorno recuerda ese entorno en la cookie (el inicio <c>/</c> vuelve a él), y
    /// <c>?company=</c> abre esa empresa: se guarda en su cookie y se redirige a la dirección sin el parámetro.
    /// </summary>
    public static IApplicationBuilder UseDotFoundryEnvironmentAddress(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        var path = http.Request.Path.Value ?? string.Empty;
        var segments = path.Split('/', 4);   // "", tenant, entorno, resto
        if (segments.Length >= 2 && string.Equals(segments[1], AdminCenter.PathSegment, StringComparison.OrdinalIgnoreCase))
        {
            // El centro de administración: sin barra final, la base de Blazor no lo cubre.
            if (segments.Length == 2 && HttpMethods.IsGet(http.Request.Method))
            {
                http.Response.Redirect(http.Request.PathBase + AdminPrefix + "/" + http.Request.QueryString);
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
            else if (HttpMethods.IsGet(http.Request.Method) && first is not ("api" or "files" or "embed"))
            {
                var options = SessionEndpoints.CookieOptions(http);
                var company = http.Request.Query["company"].ToString();
                if (!string.Equals(http.Request.Cookies[SessionEndpoints.EnvironmentCookie], runtime.Name, StringComparison.Ordinal))
                {
                    http.Response.Cookies.Append(SessionEndpoints.EnvironmentCookie, runtime.Name, options);
                    // Otro entorno tiene otras empresas: la de la cookie deja de valer salvo que la dirección traiga una.
                    if (company.Length == 0) http.Response.Cookies.Delete(SessionEndpoints.CompanyCookie);
                }
                if (company.Length > 0)
                {
                    http.Response.Cookies.Append(SessionEndpoints.CompanyCookie, company, options);
                    var query = QueryHelpers.ParseQuery(http.Request.QueryString.Value);
                    query.Remove("company");
                    var builder = new QueryBuilder(query.SelectMany(q => q.Value.Select(v => KeyValuePair.Create(q.Key, v ?? string.Empty))));
                    http.Response.Redirect(http.Request.PathBase + http.Request.Path + builder.ToQueryString());
                    return;
                }
            }
        }
        await next(http);
    });

    /// <summary>
    /// Después del enrutado: una página de entorno pedida sin prefijo (<c>/</c>, <c>/customers</c>, <c>/page/…</c>) redirige a
    /// la misma bajo el entorno recordado, con su query. Las páginas de la plataforma y de cuenta se quedan donde están.
    /// </summary>
    public static IApplicationBuilder UseDotFoundryLegacyAddresses(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        if (FromRequest(http) is null && (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method))
            && http.GetEndpoint()?.Metadata.GetMetadata<ComponentTypeMetadata>()?.Type is { } page && IsEnvironmentPage(page)
            && Remembered(http.RequestServices.GetRequiredService<EnvironmentRegistry>(), http.Request.Cookies[SessionEndpoints.EnvironmentCookie]) is { } target)
        {
            var path = http.Request.Path.Value is { Length: > 1 } value ? value : "/";
            http.Response.Redirect(Prefix(target) + path + http.Request.QueryString);
            return;
        }
        await next(http);
    });

    /// <summary>Si una página es de un entorno (lleva prefijo) o de la plataforma (las de cuenta).</summary>
    public static bool IsEnvironmentPage(Type page)
        => !page.IsDefined(typeof(PlatformPageAttribute), inherit: true);
}

/// <summary>
/// Página de la plataforma, no de un entorno: las de cuenta (iniciar sesión, acceso denegado). Se sirve sin el prefijo
/// <c>/{tenant}/{entorno}</c> (ver <see cref="EnvironmentAddress"/>).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true)]
public sealed class PlatformPageAttribute : Attribute;
