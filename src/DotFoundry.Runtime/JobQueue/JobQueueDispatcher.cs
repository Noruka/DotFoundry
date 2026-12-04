using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.JobQueue;

/// <summary>
/// The job queue dispatcher: every <see cref="JobQueueOptions.Interval"/>, and right away when a ready entry is committed
/// (<see cref="Wake"/>), it walks the environments, moves to error the entries stuck in process (the server restarted:
/// beyond their timeout plus a margin), claims with <c>FOR UPDATE SKIP LOCKED</c> the ready entries that are due (one per
/// category, and none from a category that already has one running), sets them to <see cref="JobQueueStatus.InProcess"/>
/// and enqueues their run on Hangfire (<see cref="ExtensionJobRunner.RunEntryAsync"/>). With several host instances
/// nothing runs twice. The table is the source of truth; Hangfire only executes.
/// </summary>
public sealed class JobQueueDispatcher(EnvironmentRegistry registry, IServiceScopeFactory scopes, JobQueueOptions options, TimeProvider time,
    IServiceProvider services, ILogger<JobQueueDispatcher> logger) : BackgroundService
{
    private readonly SemaphoreSlim _wake = new(0, 1);

    /// <summary>Wakes the dispatcher (a ready entry was committed) so it does not wait for the next pass.</summary>
    public void Wake()
    {
        try { if (_wake.CurrentCount == 0) _wake.Release(); }
        catch (SemaphoreFullException) { }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Dispatching the job queue failed.");
            }
            try
            {
                await _wake.WaitAsync(options.Interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One pass over all environments; enqueues on Hangfire what it claims.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        var total = 0;
        foreach (var environment in registry.Environments.Where(e => !e.IsControlPlane))
        {
            try
            {
                total += (await RunAsync(environment, inline: false, cancellationToken)).Count;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Dispatching the job queue of {Environment} failed.", environment.Name);
            }
        }
        return total;
    }

    /// <summary>
    /// One pass over an environment's queue: recovers crashed entries and claims what is due. With <paramref name="inline"/>
    /// (tests) it runs each claimed entry right here, one after another, instead of enqueuing it on Hangfire.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> RunAsync(EnvironmentRuntime environment, bool inline = false, CancellationToken cancellationToken = default)
    {
        List<Guid> claimed;
        await using (var scope = environment.CreateScope(scopes))
        {
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
            await using var context = await factory.CreateDbContextAsync(cancellationToken);
            if (context.Metadata.FindTable(typeof(JobQueueEntry)) is null) return [];
            var now = time.GetUtcNow();
            await RecoverAsync(context, environment, now, cancellationToken);
            // Nothing due (the common case): skip the transaction.
            if (!await context.Set<JobQueueEntry>().AnyAsync(e => e.Status == JobQueueStatus.Ready && e.NextRunAt <= now, cancellationToken))
                return [];
            claimed = await ClaimAsync(context, now, cancellationToken);
        }
        foreach (var id in claimed)
        {
            if (inline)
            {
                await using var scope = environment.CreateScope(scopes);
                await scope.ServiceProvider.GetRequiredService<ExtensionJobRunner>().RunEntryAsync(environment.Name, id, cancellationToken);
            }
            else
            {
                var client = services.GetRequiredService<IBackgroundJobClient>();
                var name = environment.Name;
                client.Enqueue<ExtensionJobRunner>(runner => runner.RunEntryAsync(name, id, CancellationToken.None));
            }
        }
        return claimed;
    }

    /// <summary>Moves what is due to "In Process", one per category and none from a busy category.</summary>
    private async Task<List<Guid>> ClaimAsync(PlatformDbContext context, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var candidates = await context.Set<JobQueueEntry>()
            .Where(e => e.Status == JobQueueStatus.Ready && e.NextRunAt <= now)
            .OrderBy(e => e.NextRunAt).Take(options.BatchSize)
            .ForUpdate(LockWait.SkipLocked)
            .ToListAsync(cancellationToken);
        var busy = (await context.Set<JobQueueEntry>().AsNoTracking()
            .Where(e => e.Status == JobQueueStatus.InProcess && e.Category != null)
            .Select(e => e.Category!).Distinct().ToListAsync(cancellationToken)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var claimed = new List<Guid>();
        foreach (var entry in candidates)
        {
            if (entry.Category is { Length: > 0 } category && !busy.Add(category))
                continue; // Another entry of its category is running (or was just claimed): wait for the next pass.
            entry.Status = JobQueueStatus.InProcess;
            entry.StartedAt = now;
            entry.AttemptCount++;
            claimed.Add(entry.Id);
        }
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return claimed;
    }

    /// <summary>
    /// Entries in process beyond their timeout (or one day without one) plus a margin: the process running them stopped.
    /// They move to error, or back to the queue if attempts remain, and their log line is closed with the reason.
    /// </summary>
    private async Task RecoverAsync(PlatformDbContext context, EnvironmentRuntime environment, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var running = await context.Set<JobQueueEntry>().Where(e => e.Status == JobQueueStatus.InProcess).ToListAsync(cancellationToken);
        var stuck = running.Where(e => e.StartedAt is { } started
            && started + (e.TimeoutMinutes > 0 ? TimeSpan.FromMinutes(e.TimeoutMinutes) : TimeSpan.FromDays(1)) + options.StuckGrace < now).ToList();
        if (stuck.Count == 0) return;
        var message = T("The process that ran the entry stopped (the server restarted or the job hung).");
        foreach (var entry in stuck)
        {
            logger.LogWarning("Job queue entry {Entry} ({Job}) of {Environment} was still in process since {Started}; marked as failed.", entry.Id, entry.Job, environment.Name, entry.StartedAt);
            ExtensionJobRunner.Fail(entry, message, now);
            var ids = new[] { entry.Id };
            await context.Set<JobQueueLogEntry>().Where(l => ids.Contains(l.EntryId) && l.Status == JobQueueLogStatus.InProcess)
                .ExecuteUpdateAsync(u => u.SetProperty(l => l.Status, JobQueueLogStatus.Error).SetProperty(l => l.EndedAt, now).SetProperty(l => l.ErrorMessage, message), cancellationToken);
        }
        await context.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>Deletes run log entries older than <see cref="JobQueueOptions.LogRetentionDays"/> in each environment (daily job).</summary>
public sealed class JobQueueLogRetention(EnvironmentRegistry registry, IServiceScopeFactory scopes, JobQueueOptions options, TimeProvider time, ILogger<JobQueueLogRetention> logger)
{
    public const string RecurringJobId = "dotfoundry:job-queue-log-retention";

    [Queue("default"), AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        foreach (var environment in registry.Environments.Where(e => !e.IsControlPlane))
        {
            try
            {
                await using var scope = environment.CreateScope(scopes);
                await CleanAsync(scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(), options.LogRetentionDays, time.GetUtcNow(), cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Cleaning the job queue log of {Environment} failed.", environment.Name);
            }
        }
    }

    public static async Task<int> CleanAsync(IDbContextFactory<PlatformDbContext> factory, int days, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        if (context.Metadata.FindTable(typeof(JobQueueLogEntry)) is null) return 0;
        var cutoff = now.AddDays(-Math.Max(1, days));
        return await context.Set<JobQueueLogEntry>().Where(l => l.StartedAt < cutoff && l.Status != JobQueueLogStatus.InProcess).ExecuteDeleteAsync(cancellationToken);
    }
}

/// <summary>Job queue services.</summary>
public static class JobQueueServiceCollectionExtensions
{
    /// <summary>
    /// The dispatcher and the log retention. With <paramref name="dispatch"/> the dispatcher runs as a background service
    /// (the host); without it (tests), call <see cref="JobQueueDispatcher.RunAsync"/> manually.
    /// </summary>
    public static IServiceCollection AddDotFoundryJobQueue(this IServiceCollection services, JobQueueOptions options, bool dispatch)
    {
        services.AddSingleton(options);
        services.AddSingleton<JobQueueDispatcher>();
        services.AddSingleton<JobQueueLogRetention>();
        services.AddScoped<DotFoundry.Jobs.IJobQueue>(provider => new JobQueueService(ExtensionExecution.Required.Db, provider));
        if (dispatch) services.AddHostedService(provider => provider.GetRequiredService<JobQueueDispatcher>());
        return services;
    }
}
