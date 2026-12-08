using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Licensing;

namespace DotFoundry.UI;

/// <summary>
/// The session (environment and company) travels in two cookies the app root reads when opening the circuit. An
/// interactive component cannot write cookies, so switching company or environment navigates with a full reload to
/// <c>/session/select</c>, which sets them and returns to the requested page, as sign-in does. A page's environment
/// also goes in its address (<see cref="EnvironmentAddress"/>), which wins over the cookie; the cookie remembers the
/// last one to open <c>/</c> and links without a prefix.
/// </summary>
public static class SessionEndpoints
{
    public const string EnvironmentCookie = "dotfoundry-environment";
    public const string CompanyCookie = "dotfoundry-company";
    public const string SelectPath = "/session/select";

    /// <summary>
    /// The address that changes the session: environment (optional), company (optional) and where to return.
    /// </summary>
    public static string SelectUrl(string? environment, string? company, string returnUrl)
    {
        var query = new List<string>();
        if (environment is not null) query.Add($"environment={Uri.EscapeDataString(environment)}");
        if (company is not null) query.Add($"company={Uri.EscapeDataString(company)}");
        query.Add($"returnUrl={Uri.EscapeDataString(returnUrl)}");
        return $"{SelectPath}?{string.Join("&", query)}";
    }

    /// <summary>How the session cookies are written: one year, HTTP only, Lax.</summary>
    public static CookieOptions CookieOptions(HttpContext http)
        => new() { HttpOnly = true, IsEssential = true, SameSite = SameSiteMode.Lax, Secure = http.Request.IsHttps, Expires = DateTimeOffset.UtcNow.AddYears(1) };

    public static IEndpointRouteBuilder MapDotFoundrySession(this IEndpointRouteBuilder endpoints)
    {
        // Only with a signed-in session and only to an environment the user is a member of: a link from another site
        // cannot switch anyone's environment or take them out of the app.
        endpoints.MapGet(SelectPath, (HttpContext http, EnvironmentRegistry registry, IEnvironmentMembership membership, string? environment, string? company, string? returnUrl) =>
        {
            var options = CookieOptions(http);
            if (environment is not null && registry.Describe(environment) is { } runtime && (runtime.IsControlPlane || membership.IsMember(http.User, runtime)))
            {
                http.Response.Cookies.Append(EnvironmentCookie, runtime.Name, options);
                // Another environment has other companies: the company cookie expires unless a new one comes along.
                if (company is null) http.Response.Cookies.Delete(CompanyCookie);
            }
            if (company is { Length: > 0 and <= 30 })
                http.Response.Cookies.Append(CompanyCookie, company, options);
            return Results.LocalRedirect(DotFoundry.Security.Endpoints.SecurityEndpoints.Local(returnUrl));
        }).RequireAuthorization();
        return endpoints;
    }
}
