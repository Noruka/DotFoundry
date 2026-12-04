using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.ControlPlane;

/// <summary>
/// The latest license check of an environment: which products it can use and until when, a signed summary of what
/// the licensor answered. The active licensor (such as the Dynasoft Hub one) writes it, and the platform reads it to
/// decide without asking the licensor. Without licensing, the table stays empty.
/// </summary>
[Table("environment_license", DataPerCompany = false), Caption("Environment License")]
public class EnvironmentLicense : TableEntity
{
    [Key, MaxLength(40), Field("environment_name"), Caption("Environment")]
    public string EnvironmentName { get; set; } = string.Empty;

    /// <summary>When the licensor last answered.</summary>
    [Field("checked_at"), Caption("Checked at")]
    public DateTimeOffset? CheckedAt { get; set; }

    /// <summary>When the last attempt was made (answered or not).</summary>
    [Field("attempted_at"), Caption("Attempted at")]
    public DateTimeOffset? AttemptedAt { get; set; }

    /// <summary>The organization the licensor recognizes for the environment; empty if it does not recognize one yet.</summary>
    [Field("organization_id"), Caption("Organization")]
    public Guid? OrganizationId { get; set; }

    /// <summary>
    /// The products with their status, period, days offline, modules, features and limits, as JSON
    /// (the runtime's <c>LicensedProduct</c>).
    /// </summary>
    [Field("products"), Caption("Products")]
    public string Products { get; set; } = "[]";

    /// <summary>The licensor's signed receipt, to verify it again offline.</summary>
    [Field("token"), Caption("Token")]
    public string? Token { get; set; }

    /// <summary>The error of the last failed check; empty if it succeeded.</summary>
    [Field("last_error"), Caption("Last error")]
    public string? LastError { get; set; }
}
