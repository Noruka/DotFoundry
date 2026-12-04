using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.ControlPlane;

/// <summary>A person's role in an organization.</summary>
public enum OrganizationRole
{
    /// <summary>Signs in to the organization's environments with the roles assigned there.</summary>
    Member,

    /// <summary>Manages the organization in the admin center: its environments, members and API clients.</summary>
    Owner,
}

/// <summary>Where a member comes from: the admin center itself or the external identity provider (the Hub, or Oidc mode with organizations).</summary>
public enum MemberSource
{
    /// <summary>Added by an owner or by platform staff in the admin center.</summary>
    Local,

    /// <summary>
    /// Copied by the platform from the organizations the identity provider supplies (the Hub, or the Oidc mode claim) at
    /// sign-in or through its webhooks; the provider is the source of truth and it cannot be edited here. Formerly named <c>Hub</c> (same value).
    /// </summary>
    External,
}

/// <summary>
/// A member of an organization (a platform customer): the platform user, by their security id, and their role.
/// Non-members cannot sign in to the organization's environments, except platform staff (super administrators and
/// technicians). With external organizations (Hub, Oidc with claim) the rows are the local copy of what the provider supplies.
/// </summary>
[Table("customer_member", DataPerCompany = false), Caption("Organization Member")]
public class CustomerMember : TableEntity
{
    [Key, MaxLength(40), Field("customer_code"), Caption("Organization")]
    public string CustomerCode { get; set; } = string.Empty;

    /// <summary>The user id in <c>dotfoundry_security.user</c>.</summary>
    [Key, Field("user_id"), Caption("User")]
    public Guid UserId { get; set; }

    [Field("role"), Caption("Role")]
    public OrganizationRole Role { get; set; }

    [Field("source"), Caption("Source")]
    public MemberSource Source { get; set; }
}
