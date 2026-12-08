namespace DotFoundry.Runtime.Quotas;

/// <summary>
/// Organization quotas (<c>DotFoundry:Quotas</c>), off by default: a self-hosted instance for one company does not need
/// them. On, the admin center gets plans and each organization is limited by its plan. See docs/quotas.md.
/// </summary>
public sealed class QuotaOptions
{
    public const string Section = "DotFoundry:Quotas";

    public bool Enabled { get; set; }

    /// <summary>Days an organization may stay over its storage before its environments become read-only.</summary>
    public int GraceDays { get; set; } = 7;

    /// <summary>Plan of an organization that has none; empty means no limits for it.</summary>
    public string? DefaultPlan { get; set; }

    /// <summary>Minutes between two measurements of the organizations' storage.</summary>
    public int MeasureEveryMinutes { get; set; } = 60;
}

/// <summary>Quota error codes (DF0420–DF0429). Not metadata compiler errors.</summary>
public static class QuotaErrors
{
    /// <summary>The organization's plan allows no more environments of that type.</summary>
    public const string EnvironmentLimit = "DF0420";

    /// <summary>The organization is over its storage after the grace period: its environments only read and delete.</summary>
    public const string ReadOnly = "DF0421";

    /// <summary>The tier is larger than the organization's plan allows.</summary>
    public const string TierNotAllowed = "DF0422";

    /// <summary>Too many requests to the environment in the last minute for its plan.</summary>
    public const string RateLimited = "DF0423";

    /// <summary>The plan or tier does not exist.</summary>
    public const string Unknown = "DF0424";
}
