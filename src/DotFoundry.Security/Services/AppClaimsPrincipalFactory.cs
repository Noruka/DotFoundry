using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// Adds the display name, the user code and, with external identity, the user's organizations and seats to the cookie;
/// the base factory adds the roles.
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
        // External identity: organizations and seats from the provider, for membership and seats.
        foreach (var organization in user.ExternalOrganizations)
            identity.AddClaim(new Claim(DotFoundry.Runtime.Licensing.LicensingClaims.Organization, organization));
        foreach (var license in user.ExternalLicenses)
            identity.AddClaim(new Claim(DotFoundry.Runtime.Licensing.LicensingClaims.License, license));
        return identity;
    }
}
