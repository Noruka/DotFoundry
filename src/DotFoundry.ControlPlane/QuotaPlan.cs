using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.ControlPlane;

/// <summary>
/// What an organization may use when quotas are on (<c>DotFoundry:Quotas:Enabled</c>): how many environments, how much
/// storage, which tiers and how many requests. Assigned to organizations through <see cref="CustomerQuota"/>. Zero in a
/// limit means unlimited.
/// </summary>
[Table("quota_plan", DataPerCompany = false), Caption("Plan")]
public class QuotaPlan : TableEntity
{
    [Key, MaxLength(20), Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [Field("max_production"), Caption("Production environments")]
    public int MaxProduction { get; set; }

    [Field("max_sandboxes"), Caption("Sandbox environments")]
    public int MaxSandboxes { get; set; }

    /// <summary>Databases plus files of all the organization's environments, in MB.</summary>
    [Field("max_storage_mb"), Caption("Storage (MB)")]
    public int MaxStorageMb { get; set; }

    /// <summary>The largest tier the organization can choose (by rank); empty means only the instance default.</summary>
    [MaxLength(20), Field("max_tier_code"), Caption("Largest tier")]
    public string? MaxTierCode { get; set; }

    /// <summary>Requests per minute to each environment (pages, API, files).</summary>
    [Field("requests_per_minute"), Caption("Requests per minute")]
    public int RequestsPerMinute { get; set; }

    /// <summary>Minutes without traffic before a container sandbox is stopped. Zero means the instance default.</summary>
    [Field("idle_minutes"), Caption("Idle minutes")]
    public int IdleMinutes { get; set; }

    public override void OnInsert()
    {
        TestField(Code, nameof(Code));
        TestField(Name, nameof(Name));
    }
}

/// <summary>
/// An organization's plan and its measured usage. Storage over the plan for longer than the grace period
/// (<c>DotFoundry:Quotas:GraceDays</c>) makes its environments read-only until usage goes back under the limit.
/// </summary>
[Table("customer_quota", DataPerCompany = false), Caption("Organization Quota")]
public class CustomerQuota : TableEntity
{
    [Key, MaxLength(40), Field("customer_code"), Caption("Organization")]
    public string CustomerCode { get; set; } = string.Empty;

    [MaxLength(20), Field("plan_code"), Caption("Plan")]
    public string? PlanCode { get; set; }

    /// <summary>Databases of the organization's environments at the last measurement, in bytes.</summary>
    [Field("database_bytes"), Caption("Databases")]
    public long DatabaseBytes { get; set; }

    /// <summary>Stored files of the organization's environments at the last measurement, in bytes.</summary>
    [Field("file_bytes"), Caption("Files")]
    public long FileBytes { get; set; }

    [Field("measured_at"), Caption("Measured")]
    public DateTimeOffset? MeasuredAt { get; set; }

    /// <summary>Since when storage is over the plan; null while it is within it.</summary>
    [Field("over_limit_since"), Caption("Over the limit since")]
    public DateTimeOffset? OverLimitSince { get; set; }

    /// <summary>The grace period ended with storage still over the plan: its environments only read and delete.</summary>
    [Field("read_only"), Caption("Read-only")]
    public bool ReadOnly { get; set; }
}
