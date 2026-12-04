using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using DotFoundry.Runtime.Security;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// Identifica un ámbito sin sesión (un trabajo en segundo plano) como un usuario de la plataforma: el mismo
/// <see cref="ClaimsPrincipal"/> que tendría su cookie (roles, nombre, código de usuario), así que
/// <see cref="PrincipalCurrentUser"/> y <see cref="PrincipalPermissions"/> lo tratan como a él. Un usuario borrado o
/// bloqueado no se suplanta. Un cliente M2M (03/12/2026, auditoría S-02: un job que encola la API) recibe la identidad de su
/// token, leída de nuevo; un cliente borrado tampoco.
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
