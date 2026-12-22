using System.ComponentModel.DataAnnotations;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Hosting;
using DotFoundry.Runtime.Quotas;
using DotFoundry.Tables;
using Microsoft.EntityFrameworkCore;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Platform;

/// <summary>An environment tier in the admin center: a virtual table over the control plane's <see cref="EnvironmentTier"/>.</summary>
[Table("platform_environment_tier", Type = TableType.Virtual), Caption("Environment Tier")]
public class PlatformEnvironmentTier : TableEntity
{
    [Key, MaxLength(20), Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [Field("rank"), Caption("Rank")]
    public int Rank { get; set; }

    [Field("cpu_cores"), Caption("CPU (cores)")]
    public decimal CpuCores { get; set; }

    [Field("memory_mb"), Caption("Memory (MB)")]
    public int MemoryMb { get; set; }

    [Field("max_connections"), Caption("Database connections")]
    public int MaxConnections { get; set; }

    [Field("parallel_jobs"), Caption("Parallel jobs")]
    public int ParallelJobs { get; set; }
}

/// <summary>A plan in the admin center: a virtual table over the control plane's <see cref="QuotaPlan"/>.</summary>
[Table("platform_quota_plan", Type = TableType.Virtual), Caption("Plan")]
public class PlatformQuotaPlan : TableEntity
{
    [Key, MaxLength(20), Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [Field("max_production"), Caption("Production environments")]
    public int MaxProduction { get; set; }

    [Field("max_sandboxes"), Caption("Sandbox environments")]
    public int MaxSandboxes { get; set; }

    [Field("max_storage_mb"), Caption("Storage (MB)")]
    public int MaxStorageMb { get; set; }

    [MaxLength(20), Field("max_tier_code"), Caption("Largest tier")]
    [TableRelation<PlatformEnvironmentTier>(DisplayField = nameof(PlatformEnvironmentTier.Name))]
    public string? MaxTierCode { get; set; }

    [Field("requests_per_minute"), Caption("Requests per minute")]
    public int RequestsPerMinute { get; set; }

    [Field("idle_minutes"), Caption("Idle minutes")]
    public int IdleMinutes { get; set; }
}

/// <summary>
/// The sizes environments can have: database connections and parallel jobs and, in a container, CPU and memory. Platform
/// staff define them; owners choose one for their environments within their plan.
/// </summary>
[Page(UsageCategory.Administration), Caption("Environment tiers"), AdminCenterPage]
public class PlatformEnvironmentTierList : ListPage<PlatformEnvironmentTier>
{
    protected override void Build(ListBuilder<PlatformEnvironmentTier> list)
    {
        list.Column(t => t.Code).Width(140);
        list.Column(t => t.Name);
        list.Column(t => t.Rank).Width(100);
        list.Column(t => t.CpuCores).Width(130);
        list.Column(t => t.MemoryMb).Width(140);
        list.Column(t => t.MaxConnections).Width(190);
        list.Column(t => t.ParallelJobs).Width(140);
        list.CardPage<PlatformEnvironmentTierCard>();
        list.OrderBy(t => t.Rank);
    }
}

[Page(DelayedInsert = true), Caption("Environment tier"), AdminCenterPage]
public class PlatformEnvironmentTierCard : CardPage<PlatformEnvironmentTier>
{
    protected override void Build(CardBuilder<PlatformEnvironmentTier> card)
    {
        card.Group("General", g =>
        {
            g.Field(t => t.Code).Editable<PlatformEnvironmentTier>(t => t.SystemCreatedAt == default);
            g.Field(t => t.Name);
            g.Field(t => t.Rank).Help("Order from small to large. A plan allows every tier up to its largest one.");
        });
        card.Group("Size", g =>
        {
            g.Field(t => t.MaxConnections).Help("Database connections of the environment. 0: the instance default (DotFoundry:EnvironmentMaxPoolSize).");
            g.Field(t => t.ParallelJobs).Help("Background jobs its container runs at the same time. 0: the default.");
            g.Field(t => t.CpuCores).Help("CPU limit of its container, in cores. 0: no limit.");
            g.Field(t => t.MemoryMb).Help("Memory limit of its container. 0: no limit.");
        });
        card.NewDialog();
    }
}

/// <summary>
/// The plans organizations can have when quotas are on: how many environments, how much storage, which tiers and how many
/// requests per minute. Only platform staff change them.
/// </summary>
[Page(UsageCategory.Administration), Caption("Plans"), AdminCenterPage]
public class PlatformQuotaPlanList : ListPage<PlatformQuotaPlan>
{
    protected override void Build(ListBuilder<PlatformQuotaPlan> list)
    {
        list.Column(p => p.Code).Width(140);
        list.Column(p => p.Name);
        list.Column(p => p.MaxProduction).Width(200);
        list.Column(p => p.MaxSandboxes).Width(190);
        list.Column(p => p.MaxStorageMb).Width(140);
        list.Column(p => p.MaxTierCode).Width(160);
        list.Column(p => p.RequestsPerMinute).Width(190);
        list.CardPage<PlatformQuotaPlanCard>();
        list.OrderBy(p => p.Code);
    }

    [PageAction("Measure usage now", Icon = Icon.Gauge, Promoted = true, Tooltip = "Measures the storage of every organization now instead of waiting for the next hourly run.")]
    public Task Measure(ActionContext<PlatformQuotaPlan> context, QuotaService quotas, IAdminCenterAccess access, CancellationToken cancellationToken)
        => QuotaActions.MeasureAsync(context, quotas, access, cancellationToken);
}

[Page(DelayedInsert = true), Caption("Plan"), AdminCenterPage]
public class PlatformQuotaPlanCard : CardPage<PlatformQuotaPlan>
{
    protected override void Build(CardBuilder<PlatformQuotaPlan> card)
    {
        card.Group("General", g =>
        {
            g.Description("0 in a limit means no limit.");
            g.Field(p => p.Code).Editable<PlatformQuotaPlan>(p => p.SystemCreatedAt == default);
            g.Field(p => p.Name);
        });
        card.Group("Limits", g =>
        {
            g.Field(p => p.MaxProduction);
            g.Field(p => p.MaxSandboxes);
            g.Field(p => p.MaxStorageMb).Help("Databases plus files of all the organization's environments. Over it for longer than the grace period, its environments become read-only.");
            g.Field(p => p.MaxTierCode).Help("The largest tier owners can choose. Empty: only the instance default; platform staff can choose any.");
            g.Field(p => p.RequestsPerMinute).Help("Per environment: pages, API calls and file downloads.");
            g.Field(p => p.IdleMinutes).Help("Minutes without requests before a container sandbox is stopped. 0: the instance default.");
        });
        card.NewDialog();
    }
}

internal static class QuotaActions
{
    public static async Task MeasureAsync(ActionContext context, QuotaService quotas, IAdminCenterAccess access, CancellationToken cancellationToken)
    {
        access.Scope(context.User).RequireStaff();
        await quotas.MeasureAsync(cancellationToken);
        context.Message(T("Usage measured."));
    }
}

/// <summary>Reads and writes a control plane table for an admin center page; only platform staff write.</summary>
public abstract class ControlPlaneTableSource<TRow, TEntity>(EnvironmentRegistry registry, EntityHooksInterceptor interceptor, IAdminCenterAccess access, ICurrentUser user,
    QuotaService quotas) : TableSource<TRow>
    where TRow : TableEntity
    where TEntity : TableEntity, new()
{
    public override TableOperations Operations => access.Scope(user).IsStaff
        ? TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete
        : TableOperations.Read;

    /// <summary>Whether the user can enter the admin center.</summary>
    protected bool Allowed(ICurrentUser caller) => PlatformErrors.Allowed(access, caller);

    protected abstract string KeyOf(TRow row);
    protected abstract System.Linq.Expressions.Expression<Func<TEntity, bool>> ByKey(string key);
    protected abstract TRow ToRow(TEntity entity);
    protected abstract void Apply(TRow row, TEntity entity);

    public override async Task<IReadOnlyList<TRow>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        await using var context = registry.ControlPlane.CreateContext(interceptor);
        return [.. (await context.Set<TEntity>().AsNoTracking().ToListAsync(cancellationToken)).Select(ToRow)];
    }

    public override Task<TRow> InsertAsync(TRow row, CancellationToken cancellationToken) => SaveAsync(row, insert: true, cancellationToken);

    public override Task<TRow> ModifyAsync(TRow row, CancellationToken cancellationToken) => SaveAsync(row, insert: false, cancellationToken);

    public override async Task DeleteAsync(TRow row, CancellationToken cancellationToken)
    {
        access.Scope(user).RequireStaff();
        await using (var context = registry.ControlPlane.CreateContext(interceptor))
        {
            await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
            {
                if (await db.Set<TEntity>().FirstOrDefaultAsync(ByKey(KeyOf(row)), cancellationToken) is { } entity)
                    db.Remove(entity);
            }, cancellationToken);
        }
        await quotas.RefreshAsync(cancellationToken);
    }

    private async Task<TRow> SaveAsync(TRow row, bool insert, CancellationToken cancellationToken)
    {
        access.Scope(user).RequireStaff();
        var key = KeyOf(row).Trim();
        if (key.Length == 0)
            throw new FieldValidationException("Code", T("Enter a code."));
        TEntity saved = new();
        await using (var context = registry.ControlPlane.CreateContext(interceptor))
        {
            await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
            {
                var entity = await db.Set<TEntity>().FirstOrDefaultAsync(ByKey(key), cancellationToken);
                if (insert && entity is not null)
                    throw new PlatformException(T("'{0}' already exists.", key));
                if (entity is null)
                {
                    entity = new TEntity();
                    db.Add(entity);
                }
                Apply(row, entity);
                saved = entity;
            }, cancellationToken);
        }
        await quotas.RefreshAsync(cancellationToken);
        return ToRow(saved);
    }
}

/// <summary>Tiers: visible with containers or quotas on; platform staff manage them.</summary>
public sealed class PlatformEnvironmentTierSource(EnvironmentRegistry registry, EntityHooksInterceptor interceptor, IAdminCenterAccess access, ICurrentUser user,
    QuotaService quotas, QuotaState state, HostingOptions hosting)
    : ControlPlaneTableSource<PlatformEnvironmentTier, EnvironmentTier>(registry, interceptor, access, user, quotas)
{
    public override bool CanAccess(ICurrentUser user) => (state.Enabled || hosting.CanStartContainers) && Allowed(user);

    protected override string KeyOf(PlatformEnvironmentTier row) => row.Code;
    protected override System.Linq.Expressions.Expression<Func<EnvironmentTier, bool>> ByKey(string key) => t => t.Code == key;

    protected override PlatformEnvironmentTier ToRow(EnvironmentTier tier) => new()
    {
        Code = tier.Code, Name = tier.Name, Rank = tier.Rank, CpuCores = tier.CpuCores, MemoryMb = tier.MemoryMb, MaxConnections = tier.MaxConnections,
        ParallelJobs = tier.ParallelJobs, SystemCreatedAt = tier.SystemCreatedAt, SystemModifiedAt = tier.SystemModifiedAt,
    };

    protected override void Apply(PlatformEnvironmentTier row, EnvironmentTier tier)
    {
        tier.Code = row.Code.Trim();
        tier.Name = string.IsNullOrWhiteSpace(row.Name) ? tier.Code : row.Name.Trim();
        tier.Rank = row.Rank;
        tier.CpuCores = Math.Max(0, row.CpuCores);
        tier.MemoryMb = Math.Max(0, row.MemoryMb);
        tier.MaxConnections = Math.Max(0, row.MaxConnections);
        tier.ParallelJobs = Math.Max(0, row.ParallelJobs);
    }
}

/// <summary>Plans: only with quotas on; platform staff manage them.</summary>
public sealed class PlatformQuotaPlanSource(EnvironmentRegistry registry, EntityHooksInterceptor interceptor, IAdminCenterAccess access, ICurrentUser user,
    QuotaService quotas, QuotaState state)
    : ControlPlaneTableSource<PlatformQuotaPlan, QuotaPlan>(registry, interceptor, access, user, quotas)
{
    public override bool CanAccess(ICurrentUser user) => state.Enabled && Allowed(user);

    protected override string KeyOf(PlatformQuotaPlan row) => row.Code;
    protected override System.Linq.Expressions.Expression<Func<QuotaPlan, bool>> ByKey(string key) => p => p.Code == key;

    protected override PlatformQuotaPlan ToRow(QuotaPlan plan) => new()
    {
        Code = plan.Code, Name = plan.Name, MaxProduction = plan.MaxProduction, MaxSandboxes = plan.MaxSandboxes, MaxStorageMb = plan.MaxStorageMb,
        MaxTierCode = plan.MaxTierCode, RequestsPerMinute = plan.RequestsPerMinute, IdleMinutes = plan.IdleMinutes,
        SystemCreatedAt = plan.SystemCreatedAt, SystemModifiedAt = plan.SystemModifiedAt,
    };

    protected override void Apply(PlatformQuotaPlan row, QuotaPlan plan)
    {
        plan.Code = row.Code.Trim();
        plan.Name = string.IsNullOrWhiteSpace(row.Name) ? plan.Code : row.Name.Trim();
        plan.MaxProduction = Math.Max(0, row.MaxProduction);
        plan.MaxSandboxes = Math.Max(0, row.MaxSandboxes);
        plan.MaxStorageMb = Math.Max(0, row.MaxStorageMb);
        plan.MaxTierCode = string.IsNullOrWhiteSpace(row.MaxTierCode) ? null : row.MaxTierCode.Trim();
        plan.RequestsPerMinute = Math.Max(0, row.RequestsPerMinute);
        plan.IdleMinutes = Math.Max(0, row.IdleMinutes);
    }
}
