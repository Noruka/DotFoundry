using System.Security.Claims;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime.Licensing;

/// <summary>
/// The claims an external identity provider (the Hub) uses to state which organizations a person belongs to and which
/// seats they hold. Written by whoever creates the cookie or validates the token; the platform only reads them.
/// </summary>
public static class LicensingClaims
{
    /// <summary>One of the person's organizations: <c>id|role</c> (<c>owner</c>, <c>admin</c> or <c>member</c>).</summary>
    public const string Organization = "dotfoundry:org";

    /// <summary>A seat the person holds: <c>organization|product</c>.</summary>
    public const string License = "dotfoundry:license";

    /// <summary>An identity's organizations with their role.</summary>
    public static IEnumerable<(Guid Organization, string Role)> Organizations(ClaimsPrincipal principal)
    {
        foreach (var claim in principal.FindAll(Organization))
        {
            var parts = claim.Value.Split('|', 2);
            if (Guid.TryParse(parts[0], out var id))
                yield return (id, parts.Length > 1 ? parts[1] : "member");
        }
    }

    /// <summary>Whether an identity holds a seat for the product in the organization (without an organization, in any).</summary>
    public static bool HasSeat(ClaimsPrincipal principal, string product, Guid? organization)
        => principal.FindAll(License).Any(c =>
        {
            var parts = c.Value.Split('|', 2);
            return parts.Length == 2 && string.Equals(parts[1], product, StringComparison.OrdinalIgnoreCase)
                && (organization is null || Guid.TryParse(parts[0], out var id) && id == organization);
        });
}

/// <summary>
/// Who can enter an environment. Without an external provider, anyone with permissions (permission sets decide); with the
/// Hub, only members of the organization of the environment's customer.
/// </summary>
public interface IEnvironmentMembership
{
    /// <summary>Whether the identity can work in the environment.</summary>
    bool IsMember(ClaimsPrincipal principal, IEnvironmentDescriptor environment);

    /// <summary>
    /// Whether the identity is platform staff who is not a member of an organization that has an owner: it enters the
    /// environment as staff, so debugging there needs the owner's consent (<c>DF0433</c>).
    /// </summary>
    bool IsStaffGuest(ClaimsPrincipal principal, IEnvironmentDescriptor environment) => false;
}

/// <summary>Without an external provider: everyone is a member of every environment.</summary>
public sealed class OpenMembership : IEnvironmentMembership
{
    public bool IsMember(ClaimsPrincipal principal, IEnvironmentDescriptor environment) => true;
}
