using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime.ChangeLog;

/// <summary>
/// Change log retention: every night, in all environments, deletes entries older than
/// <see cref="ChangeLogSetup.RetentionDays"/> days (365 without setup; 0 deletes none). Deletes in batches with plain SQL,
/// so it neither locks the table nor goes through the hooks that prevent deleting entries by hand.
/// </summary>
public sealed class ChangeLogRetention(EnvironmentRegistry registry, IServiceScopeFactory scopes, TimeProvider time, ILogger<ChangeLogRetention> logger)
{
    public const string RecurringJobId = "dotfoundry:change-log-retention";

    /// <summary>Rows per statement.</summary>
    public const int BatchSize = 10_000;

    [Hangfire.AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        foreach (var runtime in registry.Environments.Where(e => !e.IsControlPlane))
        {
            try
            {
                var removed = await CleanAsync(runtime, cancellationToken);
                if (removed > 0)
                    logger.LogInformation("Change log retention of {Environment}: {Count} entries removed.", runtime.Name, removed);
            }
            catch (Npgsql.NpgsqlException ex)
            {
                logger.LogError(ex, "Change log retention of {Environment} failed.", runtime.Name);
            }
        }
    }

    /// <summary>One pass over an environment; returns the deleted entries.</summary>
    public async Task<int> CleanAsync(EnvironmentRuntime runtime, CancellationToken cancellationToken = default)
    {
        await using var scope = runtime.CreateScope(scopes);
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        return await CleanAsync(factory, null, cancellationToken);
    }

    /// <summary>
    /// Deletes entries older than <paramref name="retentionDays"/> days (if omitted, the configured days) in the
    /// <paramref name="factory"/> database. Returns the deleted entries.
    /// </summary>
    public async Task<int> CleanAsync(IDbContextFactory<PlatformDbContext> factory, int? retentionDays, CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        if (context.Metadata.FindTable(typeof(ChangeLogEntry)) is null) return 0;
        var days = retentionDays ?? (await context.Set<ChangeLogSetup>().AsNoTracking().FirstOrDefaultAsync(cancellationToken))?.RetentionDays ?? ChangeLogDefaults.RetentionDays;
        if (days <= 0) return 0;
        var cutoff = time.GetUtcNow().AddDays(-days);
        var total = 0;
        while (true)
        {
            var sql = $"delete from {ChangeLogQueue.QualifiedTable} where entry_id in (select entry_id from {ChangeLogQueue.QualifiedTable} where changed_at < {{0}} limit {BatchSize})";
            var removed = await context.Database.ExecuteSqlRawAsync(sql, [cutoff], cancellationToken);
            total += removed;
            if (removed < BatchSize) return total;
        }
    }
}
