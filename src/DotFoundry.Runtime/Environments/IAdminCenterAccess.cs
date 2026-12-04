using DotFoundry.Extensions;

namespace DotFoundry.Runtime.Environments;

/// <summary>How much someone administers in the admin center.</summary>
public enum AdminCenterLevel
{
    /// <summary>No access to the admin center.</summary>
    None,

    /// <summary>Owner of one or more organizations: only their own.</summary>
    Owner,

    /// <summary>Platform technician: everything except managing super administrators and technicians.</summary>
    Technician,

    /// <summary>Super administrator: everything.</summary>
    Super,
}

/// <summary>
/// What someone administers in the admin center: their level and, for an owner, the codes of their organizations
/// (the control plane's customers). The admin center's page sources filter rows and actions with it.
/// </summary>
public sealed record AdminCenterScope(AdminCenterLevel Level, IReadOnlySet<string> Organizations)
{
    public static AdminCenterScope None { get; } = new(AdminCenterLevel.None, new HashSet<string>());

    public static AdminCenterScope Super { get; } = new(AdminCenterLevel.Super, new HashSet<string>());

    /// <summary>Whether they can enter the admin center.</summary>
    public bool IsAllowed => Level != AdminCenterLevel.None;

    /// <summary>Platform staff (super administrator or technician): sees and administers every organization.</summary>
    public bool IsStaff => Level is AdminCenterLevel.Super or AdminCenterLevel.Technician;

    /// <summary>Whether they administer the organization (staff administer all of them).</summary>
    public bool Covers(string? customerCode)
        => IsStaff || customerCode is not null && Organizations.Contains(customerCode);

    /// <summary>An owner of these organizations.</summary>
    public static AdminCenterScope Owner(IEnumerable<string> organizations)
    {
        var set = new HashSet<string>(organizations, StringComparer.OrdinalIgnoreCase);
        return set.Count == 0 ? None : new AdminCenterScope(AdminCenterLevel.Owner, set);
    }
}

/// <summary>
/// Who can enter the admin center (<c>/admin</c>) and what they administer there. This is the security hook: without
/// security (tests) <see cref="AllowAllAdminCenterAccess"/> grants super administrator; with it, the Administrator role is
/// super administrator, Technician is technician, and organization owners own their organizations.
/// </summary>
public interface IAdminCenterAccess
{
    /// <summary>What the acting user administers. Implementations must answer without blocking.</summary>
    ValueTask<AdminCenterScope> ScopeAsync(ICurrentUser user, CancellationToken cancellationToken = default);
}

/// <summary>Without registered authentication the admin center is open, like the rest of the platform.</summary>
public sealed class AllowAllAdminCenterAccess : IAdminCenterAccess
{
    public ValueTask<AdminCenterScope> ScopeAsync(ICurrentUser user, CancellationToken cancellationToken = default) => ValueTask.FromResult(AdminCenterScope.Super);
}
