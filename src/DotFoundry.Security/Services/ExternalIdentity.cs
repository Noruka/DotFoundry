using System.Security.Claims;
using DotFoundry.Extensions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Licensing;

namespace DotFoundry.Security.Services;

/// <summary>
/// Environment membership from organization claims, with an external identity provider: a person gets into an
/// environment if they are a member of the organization of the environment's customer. Platform staff (super
/// administrators and technicians), local M2M clients (limited by their organization and environment list) and anonymous
/// visitors skip this check; a blocked customer lets nobody in except platform staff.
/// </summary>
public sealed class ClaimEnvironmentMembership(LicensingState state) : IEnvironmentMembership
{
    public bool IsMember(ClaimsPrincipal principal, IEnvironmentDescriptor environment)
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
/// Seats from license claims: a signed-in person holds the seats the external provider put in their identity. An M2M
/// client, a process or an anonymous visitor holds no seat.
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
