using System.Security.Claims;
using DotFoundry.Extensions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Licensing;

namespace DotFoundry.Security.Services;

/// <summary>
/// Pertenencia a un entorno por los claims de organización (24/11/2026), con un proveedor de identidad externo: una
/// persona entra en un entorno si es miembro de la organización del cliente del entorno. El personal de la plataforma
/// (superadministradores y técnicos), los clientes M2M locales (los limita su organización y su lista de entornos) y quien
/// no tiene sesión no pasan por aquí; un cliente bloqueado no deja entrar a nadie más que al personal de la plataforma.
/// </summary>
public sealed class ClaimEnvironmentMembership(LicensingState state) : IEnvironmentMembership
{
    public bool IsMember(ClaimsPrincipal principal, EnvironmentRuntime environment)
    {
        if (environment.IsControlPlane || principal.Identity?.IsAuthenticated != true || PlatformAdminCenterAccess.IsStaff(principal))
            return true;
        if (principal.HasClaim(c => c.Type == SecurityDefaults.ClientIdClaim) && !principal.HasClaim(c => c.Type == LicensingClaims.Organization))
            return OrganizationEnvironmentMembership.ClientFits(principal, environment);
        if (state.Customer(environment.CustomerCode) is not { } customer)
            return false;
        if (customer.Blocked)
            return false;
        return customer.OrganizationId is not { } organization
            || LicensingClaims.Organizations(principal).Any(o => o.Organization == organization);
    }
}

/// <summary>
/// Asientos por los claims de licencia (24/11/2026): una persona con sesión ocupa los que el proveedor externo puso en su
/// identidad. Un cliente M2M, un proceso o un visitante sin sesión no ocupan asiento.
/// </summary>
public sealed class ClaimSeatLicenses(ICurrentUser user) : ISeatLicenses
{
    public bool HasSeat(string product, Guid? organizationId)
    {
        var principal = user.Principal;
        if (principal.Identity?.IsAuthenticated != true || principal.HasClaim(c => c.Type == SecurityDefaults.ClientIdClaim) && !principal.HasClaim(c => c.Type == LicensingClaims.Organization))
            return true;
        return LicensingClaims.HasSeat(principal, product, organizationId);
    }
}
