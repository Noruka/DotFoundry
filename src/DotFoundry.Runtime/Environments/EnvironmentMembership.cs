using System.Security.Claims;

namespace DotFoundry.Runtime.Environments;

/// <summary>
/// Who can enter an environment. Without security registered, anyone (permission sets decide); with it, the members of
/// the organization of the environment's customer and platform staff.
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

/// <summary>Without security: everyone is a member of every environment.</summary>
public sealed class OpenMembership : IEnvironmentMembership
{
    public bool IsMember(ClaimsPrincipal principal, IEnvironmentDescriptor environment) => true;
}

/// <summary>Organization membership error codes (range <c>DF0330</c>–<c>DF0339</c>, docs/errors.md).</summary>
public static class MembershipErrors
{
    /// <summary>The person is not a member of the organization of the environment's customer, or it is blocked.</summary>
    public const string NotMember = "DF0330";
}
