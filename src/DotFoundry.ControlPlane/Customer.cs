using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.ControlPlane;

/// <summary>A platform customer: owns one or more environments.</summary>
[Table("customer", DataPerCompany = false), Caption("Customer")]
public class Customer : TableEntity
{
    /// <summary>Stable lowercase code (<c>acme</c> or a GUID such as <c>77f3b87b-3ce3-472c-b539-8f7f349b4feb</c>): it is the tenant in the URL and part of the database names of its environments.</summary>
    [Key, MaxLength(40), Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(200), Field("contact_email"), Caption("Contact e-mail")]
    public string? ContactEmail { get; set; }

    /// <summary>
    /// The customer's organization at the external identity provider, when people's organizations come from it (Oidc
    /// mode with an organizations claim); empty otherwise.
    /// </summary>
    [Field("external_organization_id"), Caption("External organization")]
    public Guid? ExternalOrganizationId { get; set; }

    /// <summary>Blocked: nobody but platform staff can sign in to its environments; nothing is deleted.</summary>
    [Field("blocked"), Caption("Blocked")]
    public bool Blocked { get; set; }

    public override void OnInsert()
    {
        TestField(Code, nameof(Code));
        TestField(Name, nameof(Name));
    }
}
