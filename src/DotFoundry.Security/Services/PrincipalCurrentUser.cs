using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Extensions;

namespace DotFoundry.Security.Services;

/// <summary>Identity of a system process (Hangfire jobs, startup): no user, all permissions.</summary>
public static class SystemUser
{
    public const string AuthenticationType = "DotFoundry.System";
    public static ClaimsPrincipal Principal { get; } = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "System")], AuthenticationType));
}

/// <summary>
/// <see cref="ICurrentUser"/> of the web host. The identity comes first from the identity fixed for the scope
/// (<see cref="DotFoundry.Runtime.Security.ScopeIdentity"/>, a job acting as whoever requested it); otherwise, in this
/// order, from the Blazor circuit's authentication state (a person with a cookie), from the HTTP request (the API with an
/// OpenIddict token, the account endpoints) or, if there is neither and the scope belongs to a process
/// (<c>ScopeIdentity.IsSystem</c>, a job), from the system user; otherwise it is anonymous. Resolved once per scope.
/// </summary>
public sealed class PrincipalCurrentUser(IServiceProvider services, IHttpContextAccessor http) : ICurrentUser
{
    private ClaimsPrincipal? _principal;
    private bool _watching;

    /// <summary>
    /// The embed link's identity if the circuit redeemed one (<see cref="EmbeddedPrincipal"/>); otherwise the session's
    /// or the token's.
    /// </summary>
    public ClaimsPrincipal Principal => services.GetService<EmbeddedPrincipal>()?.Principal ?? (_principal ??= Resolve());

    public Guid UserId => Guid.TryParse(Principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? Principal.FindFirstValue("sub"), out var id) ? id : Guid.Empty;

    public string DisplayName => Principal.FindFirstValue(SecurityClaims.DisplayName) ?? Principal.Identity?.Name ?? "Anonymous";

    public string? UserCode => Principal.FindFirstValue(SecurityClaims.UserCode);

    public IReadOnlyCollection<string> Roles => Principal.Identities
        .SelectMany(identity => identity.FindAll(identity.RoleClaimType))
        .Select(claim => claim.Value)
        .Distinct(StringComparer.Ordinal)
        .ToList();

    private ClaimsPrincipal Resolve()
    {
        // A job acting as a user (an inbox report) fixes its identity before using it.
        var scope = services.GetService<DotFoundry.Runtime.Security.ScopeIdentity>();
        if (scope?.Principal is { } fixedPrincipal)
            return fixedPrincipal;
        var state = services.GetService<AuthenticationStateProvider>();
        if (state is not null)
        {
            try
            {
                var task = state.GetAuthenticationStateAsync();
                // A circuit always has a state (authenticated or anonymous) and it is used as is. If it changes
                // (revalidation makes it anonymous), it is read again and permissions are recomputed.
                if (task.IsCompletedSuccessfully)
                {
                    if (!_watching)
                    {
                        _watching = true;
                        state.AuthenticationStateChanged += _ => _principal = null;
                    }
                    return task.Result.User;
                }
            }
            catch (InvalidOperationException)
            {
                // Not a Blazor circuit: the provider has no state.
            }
        }
        if (http.HttpContext?.User is { Identity.IsAuthenticated: true } user)
            return user;
        // No circuit and no request: the system user only if the scope belongs to a platform process; otherwise nobody,
        // so a scope without an identity never acts with full permissions.
        if (http.HttpContext is null && scope?.IsSystem == true)
            return SystemUser.Principal;
        return new ClaimsPrincipal(new ClaimsIdentity());
    }
}

/// <summary>Platform-specific claims.</summary>
public static class SecurityClaims
{
    public const string DisplayName = "dotfoundry:display_name";
    public const string UserCode = "dotfoundry:user_code";
}
