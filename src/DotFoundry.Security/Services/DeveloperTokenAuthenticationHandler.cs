using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using DotFoundry.Runtime.Extensions.Development;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// A developer token (<see cref="SecurityDefaults.DeveloperTokenScheme"/>, <c>Authorization: Bearer dfdev_…</c>): valid
/// for the sandbox in the address, not expired, with a proof signed by the key it was issued to (<see cref="DeveloperProof"/>),
/// and its owner still an unlocked super administrator. The identity is the
/// owner's, as their sign-in would build it, plus <see cref="DeveloperTokens.TokenClaim"/>. Without such a header it does nothing.
/// </summary>
public sealed class DeveloperTokenAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    DeveloperTokens tokens, DeveloperProof proofs, UserManager<AppUser> users, IUserClaimsPrincipalFactory<AppUser> principals)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!AuthenticationHeaderValue.TryParse(Request.Headers.Authorization, out var header)
            || !string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            || header.Parameter is not { } token || !token.StartsWith(DeveloperTokens.Prefix, StringComparison.Ordinal))
            return AuthenticateResult.NoResult();
        var tenant = Context.GetRouteValue("tenant") as string;
        var environment = Context.GetRouteValue("environment") as string;
        var identity = await tokens.ValidateAsync(token, tenant, environment, Context.RequestAborted);
        if (identity is null)
        {
            Logger.LogWarning("Developer token rejected for {Tenant}/{Environment} from {Address}. ({Code})", tenant, environment, Context.Connection.RemoteIpAddress, DeveloperPublishErrors.TokenRejected);
            return AuthenticateResult.Fail("Unknown or expired developer token, or one for another environment.");
        }
        if (!proofs.Verify(Request.Headers[DeveloperProof.HeaderName].ToString(), identity.PublicKey, Request.Method,
                Microsoft.AspNetCore.Http.Extensions.UriHelper.GetEncodedPathAndQuery(Request), out var reason))
        {
            Logger.LogWarning("Developer token {Token} without a valid proof from {Address}: {Reason} ({Code})", identity.TokenId, Context.Connection.RemoteIpAddress, reason,
                DotFoundry.Runtime.Security.SecurityHardeningErrors.DeveloperProofRejected);
            return AuthenticateResult.Fail($"{reason} ({DotFoundry.Runtime.Security.SecurityHardeningErrors.DeveloperProofRejected})");
        }
        var user = await users.FindByIdAsync(identity.UserId.ToString());
        if (user is null || await users.IsLockedOutAsync(user) || !await users.IsInRoleAsync(user, SecurityDefaults.AdministratorRole))
        {
            Logger.LogWarning("Developer token {Token}: its owner {User} is no longer an active super administrator. ({Code})", identity.TokenId, identity.UserId, DeveloperPublishErrors.TokenRejected);
            return AuthenticateResult.Fail("The owner of the developer token is no longer a super administrator.");
        }
        var principal = await principals.CreateAsync(user);
        var claims = new ClaimsIdentity(principal.Claims, Scheme.Name, ClaimTypes.Name, ClaimTypes.Role);
        claims.AddClaim(new Claim(DeveloperTokens.TokenClaim, identity.TokenId.ToString()));
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(claims), Scheme.Name));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.Append("WWW-Authenticate", "Bearer realm=\"DotFoundry\"");
        Response.ContentType = "application/json";
        var result = await HandleAuthenticateOnceSafeAsync();
        var reason = result.Failure?.Message ?? "Send a developer token in the Authorization header.";
        var proof = reason.EndsWith($"({DotFoundry.Runtime.Security.SecurityHardeningErrors.DeveloperProofRejected})", StringComparison.Ordinal);
        await Response.WriteAsync(JsonSerializer.Serialize(new { error = proof
            ? new { code = DotFoundry.Runtime.Security.SecurityHardeningErrors.DeveloperProofRejected, message = reason }
            : new { code = DeveloperPublishErrors.TokenRejected, message = $"{reason} ({DeveloperPublishErrors.TokenRejected})" } }));
    }

    protected override async Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        Response.ContentType = "application/json";
        await Response.WriteAsync(JsonSerializer.Serialize(new { error = new { code = DeveloperPublishErrors.TokenRejected,
            message = $"Only super administrators publish extensions. ({DeveloperPublishErrors.TokenRejected})" } }));
    }
}
