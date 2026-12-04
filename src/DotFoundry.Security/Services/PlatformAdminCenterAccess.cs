using System.Security.Claims;
using DotFoundry.ControlPlane;
using DotFoundry.Extensions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Licensing;

namespace DotFoundry.Security.Services;

/// <summary>
/// Quién administra qué en el centro de administración (26/11/2026), con la seguridad registrada: el rol
/// <see cref="SecurityDefaults.AdministratorRole"/> es superadministrador y <see cref="SecurityDefaults.TechnicianRole"/> es
/// técnico, los dos en toda la plataforma; un propietario lo es de las organizaciones en las que es <c>Owner</c>
/// (<see cref="OrganizationMembers"/>) y, con el Hub, de las que el Hub le da como <c>owner</c> o <c>admin</c> (Shiruka: un
/// admin del Hub cuenta como propietario). Un proceso del sistema lo puede todo; un cliente de la API y un visitante, nada.
/// </summary>
public sealed class PlatformAdminCenterAccess(OrganizationMembers members, LicensingState licensing) : IAdminCenterAccess
{
    public ValueTask<AdminCenterScope> ScopeAsync(ICurrentUser user, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(Of(user.Principal, members, licensing));

    public static AdminCenterScope Of(ClaimsPrincipal principal, OrganizationMembers members, LicensingState licensing)
    {
        if (principal.Identity?.AuthenticationType == SystemUser.AuthenticationType)
            return AdminCenterScope.Super;
        if (principal.Identity?.IsAuthenticated != true || principal.HasClaim(c => c.Type == SecurityDefaults.ClientIdClaim) || EmbeddedPrincipal.IsEmbedded(principal))
            return AdminCenterScope.None;
        if (principal.IsInRole(SecurityDefaults.AdministratorRole))
            return AdminCenterScope.Super;
        if (principal.IsInRole(SecurityDefaults.TechnicianRole))
            return new AdminCenterScope(AdminCenterLevel.Technician, new HashSet<string>());
        var owned = new List<string>();
        if (UserIdOf(principal) is { } userId)
            owned.AddRange(members.OwnedBy(userId));
        foreach (var (organization, role) in LicensingClaims.Organizations(principal))
            if (IsOwnerRole(role) && licensing.CustomerOf(organization) is { } customer)
                owned.Add(customer.Code);
        return AdminCenterScope.Owner(owned);
    }

    /// <summary>Si un rol de organización del Hub es de propietario: <c>owner</c> y <c>admin</c>.</summary>
    public static bool IsOwnerRole(string? role) => role is not null && (role.Equals("owner", StringComparison.OrdinalIgnoreCase) || role.Equals("admin", StringComparison.OrdinalIgnoreCase));

    /// <summary>El papel en la plataforma de un rol de organización del Hub.</summary>
    public static OrganizationRole RoleOf(string? hubRole) => IsOwnerRole(hubRole) ? OrganizationRole.Owner : OrganizationRole.Member;

    /// <summary>Si la identidad es personal de la plataforma (superadministrador o técnico).</summary>
    public static bool IsStaff(ClaimsPrincipal principal) => SecurityDefaults.StaffRoles.Any(principal.IsInRole);

    /// <summary>El id del usuario de la identidad, o null.</summary>
    public static Guid? UserIdOf(ClaimsPrincipal principal)
        => Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub"), out var id) ? id : null;
}

/// <summary>
/// Pertenencia en modo Local (26/11/2026): una persona entra en un entorno si es miembro de su organización
/// (<see cref="OrganizationMembers"/>); el personal de la plataforma entra en todos. Un cliente de la API de una organización
/// solo en los de esa organización; uno de la plataforma, en los de su lista de entornos (la comprueba la API). Una
/// organización bloqueada no deja entrar a nadie más que al personal de la plataforma.
/// </summary>
public sealed class OrganizationEnvironmentMembership(OrganizationMembers members, LicensingState state) : IEnvironmentMembership
{
    public bool IsMember(ClaimsPrincipal principal, EnvironmentRuntime environment)
    {
        if (environment.IsControlPlane || principal.Identity?.IsAuthenticated != true || PlatformAdminCenterAccess.IsStaff(principal))
            return true;
        if (state.Customer(environment.CustomerCode) is { Blocked: true })
            return false;
        if (principal.HasClaim(c => c.Type == SecurityDefaults.ClientIdClaim))
            return ClientFits(principal, environment);
        // Un enlace incrustado lleva la identidad de su cliente: la comprueba la API que lo firmó.
        if (EmbeddedPrincipal.IsEmbedded(principal))
            return true;
        return PlatformAdminCenterAccess.UserIdOf(principal) is { } userId && members.IsMember(userId, environment.CustomerCode);
    }

    /// <summary>Un cliente de una organización solo entra en los entornos de esa organización.</summary>
    public static bool ClientFits(ClaimsPrincipal principal, EnvironmentRuntime environment)
        => principal.FindFirst(DotFoundry.Runtime.Api.ApiService.OrganizationClaim)?.Value is not { Length: > 0 } organization
            || string.Equals(organization, environment.CustomerCode, StringComparison.OrdinalIgnoreCase);
}
