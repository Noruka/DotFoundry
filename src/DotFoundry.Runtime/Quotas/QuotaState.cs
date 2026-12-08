using System.Collections.Frozen;
using DotFoundry.ControlPlane;
using Microsoft.EntityFrameworkCore;

namespace DotFoundry.Runtime.Quotas;

/// <summary>
/// The quota settings every request and save reads without a query: plans, tiers, each organization's plan and which
/// organizations are read-only. Refreshed from the control plane every minute (<see cref="QuotaRefresher"/>) and right
/// after the admin center or the measurement changes them.
/// </summary>
public sealed class QuotaState(QuotaOptions options)
{
    private Snapshot _snapshot = Snapshot.Empty;

    public bool Enabled => options.Enabled;

    public QuotaOptions Options => options;

    /// <summary>Whether the organization's environments only read and delete.</summary>
    public bool IsReadOnly(string customerCode) => options.Enabled && _snapshot.ReadOnly.Contains(customerCode);

    /// <summary>The organization's plan (its own or the default), or null for no limits.</summary>
    public QuotaPlan? PlanOf(string customerCode)
    {
        if (!options.Enabled) return null;
        var snapshot = _snapshot;
        var code = snapshot.CustomerPlans.GetValueOrDefault(customerCode) ?? options.DefaultPlan;
        return code is null ? null : snapshot.Plans.GetValueOrDefault(code);
    }

    /// <summary>A tier by code, or null.</summary>
    public EnvironmentTier? Tier(string? code) => code is null ? null : _snapshot.Tiers.GetValueOrDefault(code);

    public IReadOnlyCollection<EnvironmentTier> Tiers => _snapshot.Tiers.Values;

    /// <summary>Reads everything again from the control plane.</summary>
    public async Task RefreshAsync(DbContext control, CancellationToken cancellationToken = default)
    {
        var tiers = await control.Set<EnvironmentTier>().AsNoTracking().ToListAsync(cancellationToken);
        if (!options.Enabled)
        {
            _snapshot = Snapshot.Empty with { Tiers = tiers.ToFrozenDictionary(t => t.Code, StringComparer.OrdinalIgnoreCase) };
            return;
        }
        var plans = await control.Set<QuotaPlan>().AsNoTracking().ToListAsync(cancellationToken);
        var quotas = await control.Set<CustomerQuota>().AsNoTracking().ToListAsync(cancellationToken);
        _snapshot = new Snapshot(
            plans.ToFrozenDictionary(p => p.Code, StringComparer.OrdinalIgnoreCase),
            tiers.ToFrozenDictionary(t => t.Code, StringComparer.OrdinalIgnoreCase),
            quotas.Where(q => q.PlanCode is not null).ToFrozenDictionary(q => q.CustomerCode, q => q.PlanCode, StringComparer.OrdinalIgnoreCase),
            quotas.Where(q => q.ReadOnly).Select(q => q.CustomerCode).ToFrozenSet(StringComparer.OrdinalIgnoreCase));
    }

    private sealed record Snapshot(FrozenDictionary<string, QuotaPlan> Plans, FrozenDictionary<string, EnvironmentTier> Tiers,
        FrozenDictionary<string, string?> CustomerPlans, FrozenSet<string> ReadOnly)
    {
        public static readonly Snapshot Empty = new(FrozenDictionary<string, QuotaPlan>.Empty, FrozenDictionary<string, EnvironmentTier>.Empty,
            FrozenDictionary<string, string?>.Empty, FrozenSet<string>.Empty);
    }
}
