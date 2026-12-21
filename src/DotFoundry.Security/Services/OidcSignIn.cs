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
/// Web sign-in against any OpenID Connect provider (<see cref="IdentityMode.Oidc"/> mode): reconfigures the security
/// OIDC scheme (<see cref="SecurityDefaults.OidcScheme"/>) with the authority, client id and secret from
/// <c>DotFoundry:Identity:Oidc</c>, code with PKCE. On return, the provider's identity becomes the Identity cookie of the
/// shadow user (<see cref="ExternalUsers"/>), so roles and permission sets stay local. If the provider does not respond,
/// the host still starts and signing in leads to the sign-in screen with <c>DF0361</c>.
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

    /// <summary>The sign-in screen with the reason the sign-in failed.</summary>
    public static string FailedPath(string code) => $"{SecurityEndpoints.LoginPath}?failed={code}";

    private static Task OnRedirectAsync(RedirectContext context)
    {
        // Without provider configuration (it does not respond) there is nowhere to go: report it on the sign-in screen.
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
        // Without end_session_endpoint (Google), or when not signing out at the provider, the platform session is
        // enough.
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
        var settings = await services.GetRequiredService<SignInSettingsService>().GetAsync(context.HttpContext.RequestAborted);
        if (!HasSecondFactor(principal, settings))
        {
            context.Fail($"The provider did not confirm a second factor ({SignInSettingsErrors.ProviderMfaMissing}).");
            return;
        }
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
        // The reason is in the message (DF0362, DF0363, DF0558); any other failure comes from the provider or the code
        // redemption.
        var code = context.Failure?.Message is { } message && ErrorCode().Match(message) is { Success: true } match
            && IdentityErrors.SignInErrors.Contains(match.Value) ? match.Value : IdentityErrors.ProviderUnavailable;
        context.Response.Redirect(FailedPath(code));
        context.HandleResponse();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Whether the provider's token meets <see cref="SignInSettings.RequireProviderMfa"/>: one of its <c>amr</c> values
    /// (a JSON array in the token, one claim each) is among the accepted ones.
    /// </summary>
    public static bool HasSecondFactor(ClaimsPrincipal principal, SignInSettings settings)
    {
        if (!settings.RequireProviderMfa) return true;
        var accepted = settings.AcceptedAmrValues;
        return principal.FindAll("amr").Any(c => accepted.Contains(c.Value, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The person according to the configured claims.</summary>
    public static ExternalPerson Person(ClaimsPrincipal principal, OidcIdentityOptions options)
    {
        var claims = options.Claims;
        var byProvider = string.Equals(principal.FindFirstValue(claims.EmailVerified), "true", StringComparison.OrdinalIgnoreCase);
        return new ExternalPerson(principal.FindFirstValue(claims.Subject), principal.FindFirstValue(claims.Email), options.TrustEmail || byProvider,
            principal.FindFirstValue(claims.Name), byProvider);
    }

    /// <summary>Who can sign in according to the configuration.</summary>
    public static ExternalLinkOptions LinkOptions(OidcIdentityOptions options)
        => new() { CreateUsers = options.NewUsers == OidcNewUsers.Create, AllowedEmailDomains = options.AllowedEmailDomains };

    /// <summary>
    /// The organizations from the configured claim; null without a claim (they are managed in the admin center).
    /// </summary>
    public static List<ExternalMembership>? Memberships(ClaimsPrincipal principal, OidcIdentityOptions options)
        => string.IsNullOrWhiteSpace(options.Claims.Organizations) ? null
            : [.. principal.FindAll(options.Claims.Organizations).Select(c => ExternalUsers.ParseMembership(c.Value)).OfType<ExternalMembership>()];

    /// <summary>Checks the Oidc mode configuration at startup (DF0360).</summary>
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
/// Provider configuration that does not fail requests while the provider is down: it returns an empty configuration and
/// retries on the next request.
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

/// <summary>
/// Wraps the configuration ASP.NET Core builds from the authority in <see cref="TolerantProviderConfiguration"/>.
/// </summary>
internal sealed class OidcProviderConfiguration : IPostConfigureOptions<OpenIdConnectOptions>
{
    public void PostConfigure(string? name, OpenIdConnectOptions options)
    {
        if (name == SecurityDefaults.OidcScheme && options.ConfigurationManager is { } inner and not TolerantProviderConfiguration)
            options.ConfigurationManager = new TolerantProviderConfiguration(inner);
    }
}
