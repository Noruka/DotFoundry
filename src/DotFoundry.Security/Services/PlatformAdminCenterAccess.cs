using System.Security.Claims;
using DotFoundry.ControlPlane;
using DotFoundry.Extensions;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Security.Services;

/// <summary>
/// Who administers what in the admin center, with security registered: the <see cref="SecurityDefaults.AdministratorRole"/>
/// role is super administrator and <see cref="SecurityDefaults.TechnicianRole"/> is technician, both across the whole
/// platform; an owner owns the organizations where they are <c>Owner</c> (<see cref="OrganizationMembers"/>). A system process
/// can do everything; an API client or a visitor, nothing.
/// </summary>
public sealed class PlatformAdminCenterAccess(OrganizationMembers members) : IAdminCenterAccess
{
    public ValueTask<AdminCenterScope> ScopeAsync(ICurrentUser user, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(Of(user.Principal, members));

    public static AdminCenterScope Of(ClaimsPrincipal principal, OrganizationMembers members)
    {
        if (principal.Identity?.AuthenticationType == SystemUser.AuthenticationType)
            return AdminCenterScope.Super;
        if (principal.Identity?.IsAuthenticated != true || principal.HasClaim(c => c.Type == SecurityDefaults.ClientIdClaim) || EmbeddedPrincipal.IsEmbedded(principal))
            return AdminCenterScope.None;
        if (principal.IsInRole(SecurityDefaults.AdministratorRole))
            return AdminCenterScope.Super;
        if (principal.IsInRole(SecurityDefaults.TechnicianRole))
            return new AdminCenterScope(AdminCenterLevel.Technician, new HashSet<string>());
        return AdminCenterScope.Owner(UserIdOf(principal) is { } userId ? members.OwnedBy(userId) : []);
    }

    /// <summary>Whether an organization role from the identity provider is an owner role: <c>owner</c> and <c>admin</c>.</summary>
    public static bool IsOwnerRole(string? role) => role is not null && (role.Equals("owner", StringComparison.OrdinalIgnoreCase) || role.Equals("admin", StringComparison.OrdinalIgnoreCase));

    /// <summary>The platform role for an organization role from the identity provider.</summary>
    public static OrganizationRole RoleOf(string? providerRole) => IsOwnerRole(providerRole) ? OrganizationRole.Owner : OrganizationRole.Member;

    /// <summary>Whether the identity is platform staff (super administrator or technician).</summary>
    public static bool IsStaff(ClaimsPrincipal principal) => SecurityDefaults.StaffRoles.Any(principal.IsInRole);

    /// <summary>The identity's user id, or null.</summary>
    public static Guid? UserIdOf(ClaimsPrincipal principal)
        => Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub"), out var id) ? id : null;
}

/// <summary>
/// Environment membership: a person gets into an environment if they are a member of its organization
/// (<see cref="OrganizationMembers"/>); platform staff get into all of them. An organization's API client only gets into
/// that organization's environments; a platform client, into those in its environment list (checked by the API). A
/// blocked organization lets nobody in except platform staff.
/// </summary>
public sealed class OrganizationEnvironmentMembership(OrganizationMembers members, CustomerDirectory customers) : IEnvironmentMembership
{
    public bool IsMember(ClaimsPrincipal principal, IEnvironmentDescriptor environment)
    {
        if (environment.IsControlPlane || principal.Identity?.IsAuthenticated != true || PlatformAdminCenterAccess.IsStaff(principal))
            return true;
        if (customers.Customer(environment.CustomerCode) is { Blocked: true })
            return false;
        if (principal.HasClaim(c => c.Type == SecurityDefaults.ClientIdClaim))
            return ClientFits(principal, environment);
        // An embed link carries its client's identity: the API that signed it checks it.
        if (EmbeddedPrincipal.IsEmbedded(principal))
            return true;
        return PlatformAdminCenterAccess.UserIdOf(principal) is { } userId && members.IsMember(userId, environment.CustomerCode);
    }

    public bool IsStaffGuest(ClaimsPrincipal principal, IEnvironmentDescriptor environment)
        => !environment.IsControlPlane && PlatformAdminCenterAccess.IsStaff(principal)
            && !(PlatformAdminCenterAccess.UserIdOf(principal) is { } userId && members.IsMember(userId, environment.CustomerCode))
            && members.Of(environment.CustomerCode).Any(m => m.Role == DotFoundry.ControlPlane.OrganizationRole.Owner);

    /// <summary>An organization's client only gets into that organization's environments.</summary>
    public static bool ClientFits(ClaimsPrincipal principal, IEnvironmentDescriptor environment)
        => principal.FindFirst(DotFoundry.Runtime.Api.ApiService.OrganizationClaim)?.Value is not { Length: > 0 } organization
            || string.Equals(organization, environment.CustomerCode, StringComparison.OrdinalIgnoreCase);
}
