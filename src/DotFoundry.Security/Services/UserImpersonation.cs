using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using DotFoundry.Runtime.Security;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// Identifies a scope without a session (a background job) as a platform user: the same <see cref="ClaimsPrincipal"/>
/// their cookie would have (roles, name, user code), so <see cref="PrincipalCurrentUser"/> and
/// <see cref="PrincipalPermissions"/> treat it as that user. A deleted or blocked user is not impersonated. An M2M client
/// (a job queued through the API) gets its token's identity, read fresh; a deleted client is not impersonated either.
/// </summary>
public sealed class UserImpersonation(UserManager<AppUser> users, IUserClaimsPrincipalFactory<AppUser> principals, ScopeIdentity identity, IServiceProvider services) : IUserImpersonation
{
    public async Task<bool> ImpersonateAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is not null)
        {
            if (await users.IsLockedOutAsync(user))
                return false;
            identity.Principal = await principals.CreateAsync(user);
            return true;
        }
        if (services.GetService<IOpenIddictApplicationManager>() is not { } applications
            || await applications.FindByIdAsync(userId.ToString(), cancellationToken) is not { } application)
            return false;
        var client = await Endpoints.SecurityEndpoints.ClientIdentityAsync(applications, services.GetRequiredService<ApiClientService>(), application);
        identity.Principal = new ClaimsPrincipal(client);
        return true;
    }
}
