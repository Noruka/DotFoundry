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
/// The DotFoundry web application in the Hub: neither the authority, the project nor the client id
/// are written in the configuration. The SDK resolves the authority and the project through Discovery
/// (<see cref="HubConnection"/>), and the client id is requested from the Hub by application name
/// (<see cref="HubSettings.WebApplication"/>, <see cref="IHubApplications"/>) the first time it is needed.
/// </summary>
public sealed class HubWebClient(IHubApplications applications, HubConnection connection, IOptions<HubOptions> hub, HubSettings settings)
{
    private string? _clientId;

    /// <summary>The client id, if already known.</summary>
    public string? KnownClientId => _clientId;

    /// <summary>The web application client id, or null if the Hub has not supplied it yet.</summary>
    public async Task<string?> ClientIdAsync(CancellationToken cancellationToken = default)
    {
        if (_clientId is not null) return _clientId;
        if (!await connection.EnsureAsync(cancellationToken)) return null;
        return _clientId = await applications.GetClientIdAsync(settings.WebApplication, cancellationToken);
    }

    /// <summary>The Hub project's audience scope, or null if the project is not known yet.</summary>
    public async Task<string?> AudienceScopeAsync(CancellationToken cancellationToken = default)
        => await connection.EnsureAsync(cancellationToken) && hub.Value.EffectiveProjectId is { } project ? HubSettings.ProjectAudienceScope(project) : null;
}

/// <summary>
/// The provider configuration (the SDK's) without failing requests while the Hub does not answer: in that case it
/// returns an empty configuration and retries on the next request. A Hub token does not validate (401) while local M2M
/// client tokens keep working; sign-in answers 503 (<see cref="HubSignIn"/>).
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
/// Web sign-in against the Hub: the same OpenID
/// Connect scheme as security, with the Hub as provider instead of the local OpenIddict. The provider configuration comes
/// from the SDK's <see cref="HubOidcConfigurationManager"/>; the client id and the audience scope are set on each
/// request. On return, organizations are read from the Hub (<see cref="HubOrganizations"/>) and the identity becomes
/// the Identity cookie of the shadow user (<see cref="HubUsers"/>), so roles and permission sets stay
/// local.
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
        // The real client id is set on each request; this value only satisfies options validation.
        oidc.ClientId = settings.WebApplication;
        oidc.ClientSecret = settings.ClientSecret;
        oidc.PushedAuthorizationBehavior = PushedAuthorizationBehavior.Disable;
        oidc.TokenValidationParameters.IssuerSigningKeyResolver = null;
        oidc.TokenValidationParameters.IssuerValidator = null;
        oidc.TokenValidationParameters.ValidateIssuer = true;
        // The id_token audience is the real client id, already resolved when sign-in was requested.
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
            // The Hub does not answer or the application is not registered: sign-in is not possible yet.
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
/// Hub tokens in the API, alongside those of local M2M
/// clients. The SDK supplies the provider configuration and the audience is the Hub project (or <c>Hub:Api:Audience</c>).
/// The organization arrives in the <c>X-Hub-Organization</c> header (<c>Hub:Api:OrganizationHeader</c>) or the
/// <c>org</c> claim, and the Hub confirms the person belongs to it, since the client sets the header. The token
/// becomes the shadow user with only that organization, so a token from another organization cannot open this one's
/// environments (DF0333, DF0330).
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
