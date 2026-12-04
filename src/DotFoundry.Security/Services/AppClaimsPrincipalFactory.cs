using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// Añade a la cookie el nombre para mostrar, el código de usuario y, con identidad externa, sus organizaciones y asientos;
/// los roles los pone la factoría base.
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
        // Identidad externa (24/11/2026): organizaciones y asientos que dio el proveedor, para la pertenencia y los asientos.
        foreach (var organization in user.ExternalOrganizations)
            identity.AddClaim(new Claim(DotFoundry.Runtime.Licensing.LicensingClaims.Organization, organization));
        foreach (var license in user.ExternalLicenses)
            identity.AddClaim(new Claim(DotFoundry.Runtime.Licensing.LicensingClaims.License, license));
        return identity;
    }
}
