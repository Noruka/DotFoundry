using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.ControlPlane;

/// <summary>
/// An environment size: how many database connections and parallel background jobs it gets and, when it runs in a
/// container, its CPU and memory. Environments point to one through <see cref="TenantEnvironment.TierCode"/>; a plan limits
/// which ones an organization can choose through <see cref="Rank"/>.
/// </summary>
[Table("environment_tier", DataPerCompany = false), Caption("Environment Tier")]
public class EnvironmentTier : TableEntity
{
    [Key, MaxLength(20), Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Order of the tiers from small to large; a plan allows every tier up to its maximum rank.</summary>
    [Field("rank"), Caption("Rank")]
    public int Rank { get; set; }

    /// <summary>CPU limit of the container, in cores (0.5, 1, 2). Zero means no limit.</summary>
    [Field("cpu_cores"), Caption("CPU (cores)")]
    public decimal CpuCores { get; set; }

    /// <summary>Memory limit of the container, in MB. Zero means no limit.</summary>
    [Field("memory_mb"), Caption("Memory (MB)")]
    public int MemoryMb { get; set; }

    /// <summary>Maximum database connections of the environment. Zero means the instance default.</summary>
    [Field("max_connections"), Caption("Database connections")]
    public int MaxConnections { get; set; }

    /// <summary>Background jobs the environment's container runs at the same time. Zero means the default.</summary>
    [Field("parallel_jobs"), Caption("Parallel jobs")]
    public int ParallelJobs { get; set; }

    public override void OnInsert()
    {
        TestField(Code, nameof(Code));
        TestField(Name, nameof(Name));
    }
}
