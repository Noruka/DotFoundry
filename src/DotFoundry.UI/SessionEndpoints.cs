using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Licensing;

namespace DotFoundry.UI;

/// <summary>
/// La sesión (entorno y empresa) viaja en dos cookies que la raíz de la aplicación lee al abrir el circuito. Un componente
/// interactivo no puede escribir cookies, así que cambiar de empresa o de entorno navega con recarga completa a
/// <c>/session/select</c>, que las fija y vuelve a la página pedida, igual que hace el inicio de sesión. El entorno de una
/// página va además en su dirección (<see cref="EnvironmentAddress"/>), que manda sobre la cookie; la cookie recuerda el
/// último para abrir <c>/</c> y los enlaces sin prefijo.
/// </summary>
public static class SessionEndpoints
{
    public const string EnvironmentCookie = "dotfoundry-environment";
    public const string CompanyCookie = "dotfoundry-company";
    public const string SelectPath = "/session/select";

    /// <summary>La dirección que cambia la sesión: entorno (opcional), empresa (opcional) y a dónde volver.</summary>
    public static string SelectUrl(string? environment, string? company, string returnUrl)
    {
        var query = new List<string>();
        if (environment is not null) query.Add($"environment={Uri.EscapeDataString(environment)}");
        if (company is not null) query.Add($"company={Uri.EscapeDataString(company)}");
        query.Add($"returnUrl={Uri.EscapeDataString(returnUrl)}");
        return $"{SelectPath}?{string.Join("&", query)}";
    }

    /// <summary>Cómo se escriben las cookies de la sesión: un año, solo HTTP, Lax.</summary>
    public static CookieOptions CookieOptions(HttpContext http)
        => new() { HttpOnly = true, IsEssential = true, SameSite = SameSiteMode.Lax, Secure = http.Request.IsHttps, Expires = DateTimeOffset.UtcNow.AddYears(1) };

    public static IEndpointRouteBuilder MapDotFoundrySession(this IEndpointRouteBuilder endpoints)
    {
        // Solo con sesión iniciada y solo hacia un entorno del que se es miembro (auditoría S-11, 03/12/2026): un enlace de
        // otro sitio no puede cambiarle el entorno a nadie ni sacarle de la aplicación.
        endpoints.MapGet(SelectPath, (HttpContext http, EnvironmentRegistry registry, IEnvironmentMembership membership, string? environment, string? company, string? returnUrl) =>
        {
            var options = CookieOptions(http);
            if (environment is not null && registry.Find(environment) is { } runtime && (runtime.IsControlPlane || membership.IsMember(http.User, runtime)))
            {
                http.Response.Cookies.Append(EnvironmentCookie, runtime.Name, options);
                // Otro entorno tiene otras empresas: la cookie de empresa caduca salvo que venga una nueva.
                if (company is null) http.Response.Cookies.Delete(CompanyCookie);
            }
            if (company is { Length: > 0 and <= 30 })
                http.Response.Cookies.Append(CompanyCookie, company, options);
            return Results.LocalRedirect(DotFoundry.Security.Endpoints.SecurityEndpoints.Local(returnUrl));
        }).RequireAuthorization();
        return endpoints;
    }
}
