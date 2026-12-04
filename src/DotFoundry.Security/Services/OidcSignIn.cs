using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using DotFoundry.Security.Endpoints;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// El inicio de sesión de la web contra cualquier proveedor OpenID Connect (modo <see cref="IdentityMode.Oidc"/>, 26/11/2026):
/// reconfigura el mismo esquema OIDC de la seguridad (<see cref="SecurityDefaults.OidcScheme"/>) con la autoridad, el
/// client id y el secreto de <c>DotFoundry:Identity:Oidc</c>, código con PKCE. Al volver, la identidad del proveedor se
/// convierte en la cookie de Identity del usuario sombra (<see cref="ExternalUsers"/>), así los roles y conjuntos de
/// permisos siguen siendo locales. Si el proveedor no responde, el host arranca igual y entrar lleva a la pantalla de
/// inicio de sesión con <c>DF0361</c>.
/// </summary>
public sealed partial class OidcSignIn(PlatformIdentityOptions identity, IHostEnvironment environment) : IConfigureNamedOptions<OpenIdConnectOptions>
{
    public void Configure(OpenIdConnectOptions options) { }

    public void Configure(string? name, OpenIdConnectOptions oidc)
    {
        if (name != SecurityDefaults.OidcScheme) return;
        var provider = identity.Oidc;
        oidc.Authority = provider.Authority!.TrimEnd('/');
        oidc.MetadataAddress = null;
        oidc.Configuration = null;
        oidc.ConfigurationManager = null;
        oidc.RequireHttpsMetadata = !environment.IsDevelopment();
        oidc.ClientId = provider.ClientId;
        oidc.ClientSecret = string.IsNullOrWhiteSpace(provider.ClientSecret) ? null : provider.ClientSecret;
        oidc.ResponseType = OpenIdConnectResponseType.Code;
        oidc.UsePkce = true;
        oidc.PushedAuthorizationBehavior = PushedAuthorizationBehavior.Disable;
        oidc.GetClaimsFromUserInfoEndpoint = false;
        oidc.MapInboundClaims = false;
        oidc.TokenValidationParameters.IssuerSigningKeyResolver = null;
        oidc.TokenValidationParameters.IssuerValidator = null;
        oidc.TokenValidationParameters.ValidateIssuer = true;
        oidc.TokenValidationParameters.NameClaimType = provider.Claims.Name;
        oidc.Scope.Clear();
        foreach (var scope in (provider.Scopes.Length == 0 ? OidcIdentityOptions.DefaultScopes : provider.Scopes).Prepend("openid").Distinct(StringComparer.Ordinal))
            oidc.Scope.Add(scope);
        oidc.Events = new OpenIdConnectEvents
        {
            OnRedirectToIdentityProvider = OnRedirectAsync,
            OnRedirectToIdentityProviderForSignOut = OnSignOutAsync,
            OnTokenValidated = OnTokenValidatedAsync,
            OnRemoteFailure = OnRemoteFailureAsync,
        };
    }

    /// <summary>La pantalla de inicio de sesión con el motivo por el que no se pudo entrar.</summary>
    public static string FailedPath(string code) => $"{SecurityEndpoints.LoginPath}?failed={code}";

    private static Task OnRedirectAsync(RedirectContext context)
    {
        // Sin configuración del proveedor (no responde) no hay a dónde ir: se cuenta en la pantalla de inicio de sesión.
        if (string.IsNullOrEmpty(context.ProtocolMessage.IssuerAddress))
        {
            context.Response.Redirect(FailedPath(IdentityErrors.ProviderUnavailable));
            context.HandleResponse();
        }
        return Task.CompletedTask;
    }

    private static Task OnSignOutAsync(RedirectContext context)
    {
        var identity = context.HttpContext.RequestServices.GetRequiredService<PlatformIdentityOptions>();
        // Sin end_session_endpoint (Google) o sin querer salir del proveedor, basta con la sesión de la plataforma.
        if (!identity.Oidc.SignOutAtProvider || string.IsNullOrEmpty(context.ProtocolMessage.IssuerAddress))
        {
            context.Response.Redirect(SecurityEndpoints.Local(context.Properties.RedirectUri));
            context.HandleResponse();
        }
        return Task.CompletedTask;
    }

    private static async Task OnTokenValidatedAsync(TokenValidatedContext context)
    {
        var services = context.HttpContext.RequestServices;
        var options = services.GetRequiredService<PlatformIdentityOptions>().Oidc;
        var principal = context.Principal ?? new ClaimsPrincipal();
        var result = await services.GetRequiredService<ExternalUsers>().LinkAsync(Person(principal, options), LinkOptions(options),
            Memberships(principal, options), cancellationToken: context.HttpContext.RequestAborted);
        if (result.User is not { } user)
        {
            context.Fail($"The person cannot sign in to this platform ({result.Error}).");
            return;
        }
        context.Principal = await services.GetRequiredService<SignInManager<AppUser>>().CreateUserPrincipalAsync(user);
        context.Properties!.IsPersistent = true;
    }

    private static Task OnRemoteFailureAsync(RemoteFailureContext context)
    {
        // El motivo va en el mensaje (DF0362, DF0363); cualquier otro fallo es del proveedor o del canje del código.
        var code = context.Failure?.Message is { } message && ErrorCode().Match(message) is { Success: true } match
            && IdentityErrors.SignInErrors.Contains(match.Value) ? match.Value : IdentityErrors.ProviderUnavailable;
        context.Response.Redirect(FailedPath(code));
        context.HandleResponse();
        return Task.CompletedTask;
    }

    /// <summary>La persona según los claims configurados.</summary>
    public static ExternalPerson Person(ClaimsPrincipal principal, OidcIdentityOptions options)
    {
        var claims = options.Claims;
        var byProvider = string.Equals(principal.FindFirstValue(claims.EmailVerified), "true", StringComparison.OrdinalIgnoreCase);
        return new ExternalPerson(principal.FindFirstValue(claims.Subject), principal.FindFirstValue(claims.Email), options.TrustEmail || byProvider,
            principal.FindFirstValue(claims.Name), byProvider);
    }

    /// <summary>Quién puede entrar según la configuración.</summary>
    public static ExternalLinkOptions LinkOptions(OidcIdentityOptions options)
        => new() { CreateUsers = options.NewUsers == OidcNewUsers.Create, AllowedEmailDomains = options.AllowedEmailDomains };

    /// <summary>Las organizaciones del claim configurado; null sin claim (se gestionan en el centro de administración).</summary>
    public static List<ExternalMembership>? Memberships(ClaimsPrincipal principal, OidcIdentityOptions options)
        => string.IsNullOrWhiteSpace(options.Claims.Organizations) ? null
            : [.. principal.FindAll(options.Claims.Organizations).Select(c => ExternalUsers.ParseMembership(c.Value)).OfType<ExternalMembership>()];

    /// <summary>Comprueba la configuración del modo Oidc al arrancar (DF0360).</summary>
    public static void Validate(OidcIdentityOptions options, bool development)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(options.Authority)) missing.Add("DotFoundry:Identity:Oidc:Authority");
        if (string.IsNullOrWhiteSpace(options.ClientId)) missing.Add("DotFoundry:Identity:Oidc:ClientId");
        if (missing.Count > 0)
            throw new InvalidOperationException($"The identity mode Oidc needs {string.Join(" and ", missing)} ({IdentityErrors.OidcMisconfigured}).");
        if (!Uri.TryCreate(options.Authority, UriKind.Absolute, out var authority) || authority.Scheme != Uri.UriSchemeHttps && !(development && authority.Scheme == Uri.UriSchemeHttp))
            throw new InvalidOperationException($"DotFoundry:Identity:Oidc:Authority must be an https address ({IdentityErrors.OidcMisconfigured}).");
    }

    [GeneratedRegex("DF03[6-9][0-9]")]
    private static partial Regex ErrorCode();
}

/// <summary>
/// La configuración del proveedor sin tumbar peticiones mientras no responde: entonces devuelve una configuración vacía y
/// lo vuelve a intentar en la siguiente (26/11/2026, como la del Hub).
/// </summary>
public sealed class TolerantProviderConfiguration(IConfigurationManager<OpenIdConnectConfiguration> inner) : IConfigurationManager<OpenIdConnectConfiguration>
{
    public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel)
    {
        try
        {
            return await inner.GetConfigurationAsync(cancel);
        }
        catch (Exception exception) when (exception is InvalidOperationException or HttpRequestException or IOException && !cancel.IsCancellationRequested)
        {
            inner.RequestRefresh();
            return new OpenIdConnectConfiguration();
        }
    }

    public void RequestRefresh() => inner.RequestRefresh();
}

/// <summary>Envuelve la configuración que monta ASP.NET Core desde la autoridad en <see cref="TolerantProviderConfiguration"/>.</summary>
internal sealed class OidcProviderConfiguration : IPostConfigureOptions<OpenIdConnectOptions>
{
    public void PostConfigure(string? name, OpenIdConnectOptions options)
    {
        if (name == SecurityDefaults.OidcScheme && options.ConfigurationManager is { } inner and not TolerantProviderConfiguration)
            options.ConfigurationManager = new TolerantProviderConfiguration(inner);
    }
}
