using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// Adds the display name and the user code to the cookie; the base factory adds the roles.
/// </summary>
public sealed class AppClaimsPrincipalFactory(UserManager<AppUser> users, RoleManager<AppRole> roles, IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<AppUser, AppRole>(users, roles, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(AppUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(SecurityClaims.DisplayName, string.IsNullOrWhiteSpace(user.DisplayName) ? user.Email ?? user.UserName ?? "" : user.DisplayName));
        if (!string.IsNullOrEmpty(user.UserCode))
            identity.AddClaim(new Claim(SecurityClaims.UserCode, user.UserCode));
        return identity;
    }
}
