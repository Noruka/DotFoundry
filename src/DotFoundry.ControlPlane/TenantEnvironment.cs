using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.ControlPlane;

/// <summary>Environment type: production, or a sandbox for testing and development.</summary>
public enum EnvironmentType
{
    Production,
    Sandbox,
}

/// <summary>Environment status; provisioning jobs perform the status changes.</summary>
public enum EnvironmentState
{
    /// <summary>Creation queued or in progress: the database is not ready yet.</summary>
    [Style(FieldStyle.Ambiguous)] Creating,
    /// <summary>Copy from another environment in progress.</summary>
    [Style(FieldStyle.Ambiguous)] Copying,
    /// <summary>Ready to use.</summary>
    [Style(FieldStyle.Favorable)] Active,
    /// <summary>Deletion queued or in progress.</summary>
    [Style(FieldStyle.Ambiguous)] Deleting,
    /// <summary>The last operation failed; the details are in <see cref="TenantEnvironment.StatusMessage"/>.</summary>
    [Style(FieldStyle.Unfavorable)] Failed,
}

/// <summary>
/// A customer environment: its own PostgreSQL database on the same server, with its installed extensions and its
/// companies. The name is unique across the platform and is what the session uses to select it.
/// </summary>
[Table("environment", DataPerCompany = false), Caption("Environment")]
public class TenantEnvironment : TableEntity
{
    /// <summary>Unique lowercase name in the platform (<c>production</c>, <c>acme-sandbox</c>).</summary>
    [Key, MaxLength(40), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(40), Field("customer_code"), Caption("Customer")]
    public string CustomerCode { get; set; } = string.Empty;

    [Field("type"), Caption("Type")]
    public EnvironmentType Type { get; set; }

    [Field("state"), Caption("State")]
    public EnvironmentState State { get; set; } = EnvironmentState.Creating;

    /// <summary>Database name on the platform's PostgreSQL server.</summary>
    [MaxLength(63), Field("database_name"), Caption("Database")]
    public string DatabaseName { get; set; } = string.Empty;

    /// <summary>Environment it was copied from, if it is a copy.</summary>
    [MaxLength(40), Field("copied_from"), Caption("Copied from")]
    public string? CopiedFrom { get; set; }

    /// <summary>
    /// Environment time zone (IANA identifier, such as <c>Europe/Madrid</c>) for work that runs without a browser: jobs, API
    /// and emails. Null means the platform's (<c>DotFoundry:TimeZone</c>).
    /// </summary>
    [MaxLength(64), Field("time_zone"), Caption("Time zone")]
    public string? TimeZone { get; set; }

    /// <summary>Result of the last operation (creation, copy, deletion): "OK" or the error.</summary>
    [Field("status_message"), Caption("Status")]
    public string? StatusMessage { get; set; }

    /// <summary>When it last became ready.</summary>
    [Field("ready_at"), Caption("Ready")]
    public DateTimeOffset? ReadyAt { get; set; }

    /// <summary>
    /// Without a platform base license, the environment is kept until this date (30-day grace period) and then
    /// deleted. Null: licensed, or licensing is not used.
    /// </summary>
    [Field("license_grace_until"), Caption("Grace period until")]
    public DateTimeOffset? LicenseGraceUntil { get; set; }

    /// <summary>
    /// Password of the environment's own PostgreSQL role (named like its database), which can only connect to that
    /// database. Stored protected with the instance's Data Protection keys by the environment registry (not as a
    /// <c>[Secret]</c> field, so lost keys never stop the environments from loading: the password is regenerated).
    /// </summary>
    [Field("database_password"), Caption("Database password")]
    public string? DatabasePassword { get; set; }

    public override void OnInsert()
    {
        TestField(Name, nameof(Name));
        TestField(CustomerCode, nameof(CustomerCode));
        TestField(DatabaseName, nameof(DatabaseName));
    }
}
