using System.Security.Claims;
using Dynasoft.Hub.Sdk;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using DotFoundry.Runtime.Licensing;
using DotFoundry.Security;
using DotFoundry.Security.Model;

namespace DotFoundry.Hub;

/// <summary>
/// La aplicación web de DotFoundry en el Hub (26/11/2026, guía del Hub): ni la autoridad ni el proyecto ni el client id
/// se escriben en la configuración. La autoridad y el proyecto los resuelve el SDK por el Discovery
/// (<see cref="HubConnection"/>) y el client id se pide al Hub por el nombre de la aplicación
/// (<see cref="HubSettings.WebApplication"/>, <see cref="IHubApplications"/>) la primera vez que hace falta.
/// </summary>
public sealed class HubWebClient(IHubApplications applications, HubConnection connection, IOptions<HubOptions> hub, HubSettings settings)
{
    private string? _clientId;

    /// <summary>El client id si ya se conoce.</summary>
    public string? KnownClientId => _clientId;

    /// <summary>El client id de la aplicación web, o null si el Hub aún no lo ha dado.</summary>
    public async Task<string?> ClientIdAsync(CancellationToken cancellationToken = default)
    {
        if (_clientId is not null) return _clientId;
        if (!await connection.EnsureAsync(cancellationToken)) return null;
        return _clientId = await applications.GetClientIdAsync(settings.WebApplication, cancellationToken);
    }

    /// <summary>El ámbito de la audiencia del proyecto del Hub, o null si aún no se conoce el proyecto.</summary>
    public async Task<string?> AudienceScopeAsync(CancellationToken cancellationToken = default)
        => await connection.EnsureAsync(cancellationToken) && hub.Value.EffectiveProjectId is { } project ? HubSettings.ProjectAudienceScope(project) : null;
}

/// <summary>
/// La configuración del proveedor (la del SDK) sin tumbar peticiones mientras el Hub no responde: entonces devuelve una
/// configuración vacía y lo vuelve a intentar en la siguiente. Un token del Hub no valida (401) y los de los clientes M2M
/// locales siguen entrando; iniciar sesión responde 503 (<see cref="HubSignIn"/>).
/// </summary>
internal sealed class HubProviderConfiguration(IConfigurationManager<OpenIdConnectConfiguration> inner) : IConfigurationManager<OpenIdConnectConfiguration>
{
    public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel)
    {
        try
        {
            return await inner.GetConfigurationAsync(cancel);
        }
        catch (Exception exception) when (exception is InvalidOperationException or HttpRequestException && !cancel.IsCancellationRequested)
        {
            return new OpenIdConnectConfiguration();
        }
    }

    public void RequestRefresh() => inner.RequestRefresh();
}

/// <summary>
/// El inicio de sesión de la web contra el Hub (24/11/2026, rehecho con la guía del 26/11/2026): el mismo esquema OpenID
/// Connect de la seguridad, con el Hub como proveedor en lugar del OpenIddict local. La configuración del proveedor sale
/// de <see cref="HubOidcConfigurationManager"/> del SDK; el client id y el ámbito de la audiencia se ponen en cada
/// petición. Al volver, las organizaciones se leen del Hub (<see cref="HubOrganizations"/>) y la identidad se convierte en
/// la cookie de Identity del usuario sombra (<see cref="HubUsers"/>), así los roles y conjuntos de permisos siguen siendo
/// locales.
/// </summary>
internal sealed class HubSignIn(IOptions<HubOptions> hub, HubConnection connection, HubSettings settings, HubWebClient client) : IConfigureNamedOptions<OpenIdConnectOptions>
{
    public void Configure(OpenIdConnectOptions options) { }

    public void Configure(string? name, OpenIdConnectOptions oidc)
    {
        if (name != SecurityDefaults.OidcScheme) return;
        oidc.Authority = null;
        oidc.MetadataAddress = null;
        oidc.Configuration = null;
        oidc.ConfigurationManager = new HubProviderConfiguration(new HubOidcConfigurationManager(connection, hub));
        // El client id de verdad se pone en cada petición; este valor solo cumple con la validación de las opciones.
        oidc.ClientId = settings.WebApplication;
        oidc.ClientSecret = settings.ClientSecret;
        oidc.PushedAuthorizationBehavior = PushedAuthorizationBehavior.Disable;
        oidc.TokenValidationParameters.IssuerSigningKeyResolver = null;
        oidc.TokenValidationParameters.IssuerValidator = null;
        oidc.TokenValidationParameters.ValidateIssuer = true;
        // El id_token lleva como audiencia el client id de verdad, que ya se resolvió al pedir el inicio de sesión.
        oidc.TokenValidationParameters.AudienceValidator = (audiences, _, _) => client.KnownClientId is { } id && audiences.Contains(id, StringComparer.Ordinal);
        oidc.TokenValidationParameters.NameClaimType = HubClaims.Name;
        oidc.Scope.Clear();
        foreach (var scope in settings.Scopes) oidc.Scope.Add(scope);
        var remoteFailure = oidc.Events.OnRemoteFailure;
        oidc.Events = new OpenIdConnectEvents
        {
            OnRemoteFailure = remoteFailure,
            OnRedirectToIdentityProvider = OnRedirectAsync,
            OnRedirectToIdentityProviderForSignOut = OnSignOutAsync,
            OnAuthorizationCodeReceived = OnCodeAsync,
            OnTokenValidated = OnTokenValidatedAsync,
        };
    }

    private static async Task OnRedirectAsync(RedirectContext context)
    {
        var client = context.HttpContext.RequestServices.GetRequiredService<HubWebClient>();
        var clientId = await client.ClientIdAsync(context.HttpContext.RequestAborted);
        var audience = await client.AudienceScopeAsync(context.HttpContext.RequestAborted);
        if (clientId is null || audience is null)
        {
            // El Hub no responde o la aplicación no está dada de alta: no se puede iniciar sesión todavía.
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.HandleResponse();
            return;
        }
        context.ProtocolMessage.ClientId = clientId;
        context.ProtocolMessage.Scope = string.Join(' ', (context.ProtocolMessage.Scope ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Append(audience).Distinct());
    }

    private static async Task OnSignOutAsync(RedirectContext context)
    {
        if (await context.HttpContext.RequestServices.GetRequiredService<HubWebClient>().ClientIdAsync(context.HttpContext.RequestAborted) is { } clientId)
            context.ProtocolMessage.ClientId = clientId;
    }

    private static async Task OnCodeAsync(AuthorizationCodeReceivedContext context)
    {
        if (context.TokenEndpointRequest is { } request
            && await context.HttpContext.RequestServices.GetRequiredService<HubWebClient>().ClientIdAsync(context.HttpContext.RequestAborted) is { } clientId)
            request.ClientId = clientId;
    }

    private static async Task OnTokenValidatedAsync(Microsoft.AspNetCore.Authentication.OpenIdConnect.TokenValidatedContext context)
    {
        var services = context.HttpContext.RequestServices;
        var memberships = await services.GetRequiredService<HubOrganizations>().OfAsync(context.TokenEndpointResponse?.AccessToken, context.HttpContext.RequestAborted);
        var user = context.Principal is { } hubPrincipal ? await services.GetRequiredService<HubUsers>().LinkAsync(hubPrincipal, memberships, context.HttpContext.RequestAborted) : null;
        if (user is null)
        {
            context.Fail("The Dynasoft Hub user cannot sign in to this platform.");
            return;
        }
        context.Principal = await services.GetRequiredService<SignInManager<AppUser>>().CreateUserPrincipalAsync(user);
        context.Properties!.IsPersistent = true;
    }
}

/// <summary>
/// Tokens del Hub en la API (24/11/2026; capacidades C1 y C2 de la guía, 26/11/2026), junto a los de los clientes M2M
/// locales. La configuración del proveedor la da el SDK y la audiencia es el proyecto del Hub (o <c>Hub:Api:Audience</c>).
/// La organización llega en la cabecera <c>X-Hub-Organization</c> (<c>Hub:Api:OrganizationHeader</c>) o en el claim
/// <c>org</c>, y se comprueba que la persona pertenece a ella con el Hub: la cabecera la pone el cliente. El token se
/// convierte en el usuario sombra con solo esa organización, así un token de otra organización no abre los entornos de
/// esta (DF0333, DF0330).
/// </summary>
internal static class HubApiAuthentication
{
    public const string Scheme = "DotFoundry.Hub";

    public static void Configure(JwtBearerOptions jwt, HubOptions hub, HubConnection connection, IOptions<HubOptions> options)
    {
        jwt.MapInboundClaims = false;
        jwt.Authority = null;
        jwt.ConfigurationManager = new HubProviderConfiguration(new HubOidcConfigurationManager(connection, options));
        if (!string.IsNullOrWhiteSpace(hub.Api.Audience))
            jwt.Audience = hub.Api.Audience;
        else
            jwt.TokenValidationParameters.AudienceValidator = (audiences, _, _) =>
                options.Value.EffectiveProjectId is { } project && audiences.Contains(project, StringComparer.Ordinal);
        jwt.Events = new JwtBearerEvents { OnTokenValidated = OnTokenValidatedAsync };
    }

    private static async Task OnTokenValidatedAsync(Microsoft.AspNetCore.Authentication.JwtBearer.TokenValidatedContext context)
    {
        var services = context.HttpContext.RequestServices;
        var hub = services.GetRequiredService<IOptions<HubOptions>>().Value;
        var licensing = services.GetRequiredService<LicensingState>();
        var header = context.HttpContext.Request.Headers[hub.Api.OrganizationHeader].ToString();
        var claimed = string.IsNullOrWhiteSpace(header) ? context.Principal?.FindFirst(hub.Api.OrganizationClaim)?.Value : header;
        if (!Guid.TryParse(claimed, out var organization) || licensing.CustomerOf(organization) is null)
        {
            context.Fail($"The Dynasoft Hub token belongs to no customer of this platform ({LicensingErrors.ForeignToken}).");
            return;
        }
        var token = (context.SecurityToken as JsonWebToken)?.EncodedToken;
        var memberships = await services.GetRequiredService<HubOrganizations>().OfAsync(token, context.HttpContext.RequestAborted);
        var tokenOrganizations = context.Principal?.FindAll(HubClaims.Organization).Select(c => c.Value) ?? [];
        var member = memberships is not null
            ? memberships.Any(m => m.OrganizationId == organization)
            : tokenOrganizations.Any(o => Guid.TryParse(o, out var id) && id == organization);
        if (!member)
        {
            context.Fail($"The Dynasoft Hub user is not a member of the organization ({LicensingErrors.NotMember}).");
            return;
        }
        var shadow = context.Principal is { } principal ? await ShadowAsync(services, principal, memberships, organization, context.HttpContext.RequestAborted) : null;
        if (shadow is null) context.Fail("The Dynasoft Hub user cannot use this platform.");
        else context.Principal = shadow;
    }

    public static async Task<ClaimsPrincipal?> ShadowAsync(IServiceProvider services, ClaimsPrincipal hub, IReadOnlyList<HubOrganizationMembership>? memberships,
        Guid organization, CancellationToken cancellationToken)
    {
        var user = await services.GetRequiredService<HubUsers>().LinkAsync(hub, memberships, cancellationToken);
        if (user is null) return null;
        var principal = await services.GetRequiredService<SignInManager<AppUser>>().CreateUserPrincipalAsync(user);
        if (principal.Identity is ClaimsIdentity identity)
        {
            foreach (var claim in identity.FindAll(LicensingClaims.Organization).ToList())
                if (!claim.Value.StartsWith($"{organization:D}|", StringComparison.OrdinalIgnoreCase))
                    identity.RemoveClaim(claim);
        }
        return principal;
    }
}
