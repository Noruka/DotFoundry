using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Quotas;

/// <summary>
/// Organization quotas on the control plane: plan checks when an environment is created or resized, and the measurement of
/// each organization's storage that turns its environments read-only after the grace period. Without
/// <c>DotFoundry:Quotas:Enabled</c> every check passes.
/// </summary>
public sealed class QuotaService(EnvironmentRegistry registry, EntityHooksInterceptor interceptor, QuotaState state, TimeProvider time, ILogger<QuotaService> logger,
    Storage.FileStores? stores = null)
{
    public const string RecurringJobId = "dotfoundry:quota-usage";

    private const long Megabyte = 1024L * 1024L;

    private PlatformDbContext Context() => registry.ControlPlane.CreateContext(interceptor);

    /// <summary>Throws DF0420 if the organization's plan allows no more environments of that type.</summary>
    public async Task CheckNewEnvironmentAsync(string customerCode, EnvironmentType type, CancellationToken cancellationToken = default)
    {
        if (state.PlanOf(customerCode) is not { } plan) return;
        var limit = type == EnvironmentType.Production ? plan.MaxProduction : plan.MaxSandboxes;
        if (limit <= 0) return;
        await using var context = Context();
        var count = await context.Set<TenantEnvironment>().CountAsync(e => e.CustomerCode == customerCode && e.Type == type, cancellationToken);
        if (count >= limit)
            throw new PlatformException(type == EnvironmentType.Production
                ? T("The plan of organization '{0}' allows {1} production environment(s). ({2})", customerCode, limit, QuotaErrors.EnvironmentLimit)
                : T("The plan of organization '{0}' allows {1} sandbox environment(s). ({2})", customerCode, limit, QuotaErrors.EnvironmentLimit));
    }

    /// <summary>
    /// Throws if the tier does not exist (DF0424) or, for someone who is not platform staff, is larger than the
    /// organization's plan allows (DF0422).
    /// </summary>
    public void CheckTier(string customerCode, string? tierCode, bool staff)
    {
        if (tierCode is null) return;
        var tier = state.Tier(tierCode) ?? throw new PlatformException(T("Tier '{0}' does not exist. ({1})", tierCode, QuotaErrors.Unknown));
        if (staff || state.PlanOf(customerCode) is not { } plan) return;
        var largest = plan.MaxTierCode is null ? null : state.Tier(plan.MaxTierCode);
        if (largest is null || tier.Rank > largest.Rank)
            throw new PlatformException(T("The plan of organization '{0}' does not include tier '{1}'. ({2})", customerCode, tier.Name, QuotaErrors.TierNotAllowed));
    }

    /// <summary>Throws DF0424 if the plan does not exist.</summary>
    public async Task SetPlanAsync(string customerCode, string? planCode, CancellationToken cancellationToken = default)
    {
        planCode = string.IsNullOrWhiteSpace(planCode) ? null : planCode.Trim();
        await using var context = Context();
        if (planCode is not null && !await context.Set<QuotaPlan>().AnyAsync(p => p.Code == planCode, cancellationToken))
            throw new PlatformException(T("Plan '{0}' does not exist. ({1})", planCode, QuotaErrors.Unknown));
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
        {
            var quota = await db.Set<CustomerQuota>().FirstOrDefaultAsync(q => q.CustomerCode == customerCode, cancellationToken);
            if (quota is null)
            {
                quota = new CustomerQuota { CustomerCode = customerCode };
                db.Add(quota);
            }
            quota.PlanCode = planCode;
        }, cancellationToken);
        await RefreshAsync(cancellationToken);
    }

    /// <summary>Every organization's quota row, by code.</summary>
    public async Task<IReadOnlyDictionary<string, CustomerQuota>> QuotasAsync(CancellationToken cancellationToken = default)
    {
        await using var context = Context();
        return await context.Set<CustomerQuota>().AsNoTracking().ToDictionaryAsync(q => q.CustomerCode, StringComparer.OrdinalIgnoreCase, cancellationToken);
    }

    /// <summary>Reads plans, tiers and read-only organizations again.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        await using var context = Context();
        await state.RefreshAsync(context, cancellationToken);
    }

    /// <summary>
    /// Measures the databases and files of every organization's environments, records it and, after the grace period over
    /// the plan's storage, makes the organization read-only; back under the limit, it can write again.
    /// </summary>
    public async Task MeasureAsync(CancellationToken cancellationToken = default)
    {
        if (!state.Enabled) return;
        await RefreshAsync(cancellationToken);
        List<TenantEnvironment> environments;
        await using (var context = Context())
            environments = await context.Set<TenantEnvironment>().AsNoTracking().Where(e => e.State == EnvironmentState.Active).ToListAsync(cancellationToken);
        var usage = new Dictionary<string, (long Database, long Files)>(StringComparer.OrdinalIgnoreCase);
        await using (var admin = new NpgsqlConnection(registry.ControlConnectionString))
        {
            await admin.OpenAsync(cancellationToken);
            foreach (var environment in environments)
            {
                try
                {
                    await using var size = new NpgsqlCommand("select pg_database_size(@name)", admin);
                    size.Parameters.AddWithValue("name", environment.DatabaseName);
                    var database = Convert.ToInt64(await size.ExecuteScalarAsync(cancellationToken) ?? 0L);
                    var (files, inDatabase) = stores is null ? (await FileBytesAsync(environment.DatabaseName, cancellationToken), 0L)
                        : await stores.FileBytesAsync(environment.DatabaseName, cancellationToken);
                    // Files in the database store are part of the database size: counted once, as files.
                    database = Math.Max(0, database - inDatabase);
                    var current = usage.GetValueOrDefault(environment.CustomerCode);
                    usage[environment.CustomerCode] = (current.Database + database, current.Files + files);
                }
                catch (NpgsqlException ex)
                {
                    logger.LogWarning(ex, "The storage of environment {Environment} could not be measured.", environment.Name);
                }
            }
        }
        var now = time.GetUtcNow();
        var grace = TimeSpan.FromDays(Math.Max(0, state.Options.GraceDays));
        await using (var context = Context())
        {
            await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
            {
                var quotas = await db.Set<CustomerQuota>().ToDictionaryAsync(q => q.CustomerCode, StringComparer.OrdinalIgnoreCase, cancellationToken);
                foreach (var customer in await db.Set<Customer>().AsNoTracking().Select(c => c.Code).ToListAsync(cancellationToken))
                {
                    if (!quotas.TryGetValue(customer, out var quota))
                    {
                        quota = new CustomerQuota { CustomerCode = customer };
                        db.Add(quota);
                    }
                    var (database, files) = usage.GetValueOrDefault(customer);
                    quota.DatabaseBytes = database;
                    quota.FileBytes = files;
                    quota.MeasuredAt = now;
                    var limit = state.PlanOf(customer) is { MaxStorageMb: > 0 } plan ? plan.MaxStorageMb * Megabyte : long.MaxValue;
                    if (database + files > limit)
                    {
                        quota.OverLimitSince ??= now;
                        quota.ReadOnly = now - quota.OverLimitSince.Value >= grace;
                    }
                    else
                    {
                        quota.OverLimitSince = null;
                        quota.ReadOnly = false;
                    }
                }
            }, cancellationToken);
        }
        await RefreshAsync(cancellationToken);
    }

    private async Task<long> FileBytesAsync(string databaseName, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(registry.ConnectionStringFor(databaseName, maxPoolSize: 2));
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("select coalesce(sum(size), 0) from dotfoundry.stored_file", connection);
        try
        {
            return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken) ?? 0L);
        }
        catch (PostgresException ex) when (ex.SqlState is "42P01" or "3F000")
        {
            return 0;
        }
    }
}

/// <summary>
/// Reads the quota settings into <see cref="QuotaState"/> at startup and every minute, so changes made on the main instance
/// reach the environment containers too.
/// </summary>
public sealed class QuotaRefresher(EnvironmentRegistry registry, Microsoft.Extensions.DependencyInjection.IServiceScopeFactory scopes, QuotaState state, TimeProvider time,
    ILogger<QuotaRefresher> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        do
        {
            try
            {
                await using var scope = registry.ControlPlane.CreateScope(scopes);
                await using var context = await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
                    .GetRequiredService<IDbContextFactory<PlatformDbContext>>(scope.ServiceProvider).CreateDbContextAsync(stoppingToken);
                await state.RefreshAsync(context, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "The quota settings could not be read; the previous ones stay in use.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
