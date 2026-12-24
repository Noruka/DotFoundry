using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Jobs;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Extensibility;

/// <summary>
/// Runs the jobs declared by extensions (<see cref="JobAttribute"/>) on Hangfire, queue <c>extensions</c>. Everything goes
/// through the environment's job queue: the dispatcher (<see cref="JobQueue.JobQueueDispatcher"/>) picks the entries that
/// are due and enqueues <see cref="RunEntryAsync"/>, which opens the log entry, runs the job in its own unit of work (with
/// the entry's company, as whoever set it to ready) and leaves the entry ready for next time, deleted or in error.
/// <see cref="RunAsync(string, string, string?, Dictionary{string, string}?, Guid?, CancellationToken)"/> runs a job
/// directly (the test kit and anything enqueued by older versions).
/// <para>
/// A job enqueued from code runs as whoever enqueued it (their permissions and user code) and does not run if that person
/// or client no longer exists; scheduled jobs run as the system. A run has a timeout (the entry's, <c>DF0386</c>); an
/// entry in process is not picked again, so a recurring job never overlaps with itself.
/// </para>
/// </summary>
public sealed class ExtensionJobRunner(EnvironmentRegistry registry, IServiceScopeFactory scopes, ILogger<ExtensionJobRunner> logger, IServiceProvider services, TimeProvider time)
{
    public const string Queue = "extensions";

    /// <summary>A run enqueued by an older version, without a requester: runs as the system.</summary>
    [Hangfire.Queue(Queue)]
    public Task RunAsync(string environment, string jobId, string? company, Dictionary<string, string>? parameters, CancellationToken cancellationToken)
        => RunAsync(environment, jobId, company, parameters, null, cancellationToken);

    /// <summary>A run enqueued or delayed from code (<see cref="IJobScheduler"/>), as <paramref name="userId"/>.</summary>
    [Hangfire.Queue(Queue)]
    public async Task RunAsync(string environment, string jobId, string? company, Dictionary<string, string>? parameters, Guid? userId, CancellationToken cancellationToken)
    {
        var runtime = registry.Find(environment);
        if (runtime is null) return;
        var job = runtime.Models.Current.Jobs.FirstOrDefault(j => j.Id == jobId);
        if (job is null)
        {
            logger.LogWarning("Job {Job} is not declared in environment {Environment} any more; skipped.", jobId, environment);
            return;
        }
        try
        {
            await RunOnceAsync(runtime, job, company, parameters ?? [], userId, job.TimeoutMinutes, null, null, cancellationToken);
        }
        catch (SessionClosedException ex)
        {
            // Not rethrown: Hangfire would run it again.
            logger.LogWarning("Job {Job} was stopped in {Environment}: {Reason}", job.Id, runtime.Name, ex.Message);
        }
    }

    /// <summary>
    /// Runs a queue entry the dispatcher moved to "In Process": opens its log line and publishes
    /// <see cref="JobQueueEntryStarting"/>, runs the job and, in another transaction, closes the log line and leaves the entry
    /// ready for next time (recurring), deletes it (one-off), or retries it or marks it failed; then publishes
    /// <see cref="JobQueueEntryFinished"/> or <see cref="JobQueueEntryFailed"/>. An entry no longer in process is not run.
    /// </summary>
    [Hangfire.Queue(Queue), AutomaticRetry(Attempts = 0)]
    public async Task RunEntryAsync(string environment, Guid entryId, CancellationToken cancellationToken)
    {
        var runtime = registry.Find(environment);
        if (runtime is null) return;
        JobQueue.JobQueueEntry entry;
        List<JobQueue.JobQueueParameter> parameters;
        int logNo;
        await using (var scope = runtime.CreateScope(scopes))
        {
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
            await using var context = await factory.CreateDbContextAsync(cancellationToken);
            var found = await context.Set<JobQueue.JobQueueEntry>().AsNoTracking().FirstOrDefaultAsync(e => e.Id == entryId, cancellationToken);
            if (found is not { Status: JobQueue.JobQueueStatus.InProcess }) return;
            entry = found;
            parameters = await context.Set<JobQueue.JobQueueParameter>().AsNoTracking().Where(p => p.EntryId == entryId).ToListAsync(cancellationToken);
            var log = new JobQueue.JobQueueLogEntry
            {
                EntryId = entry.Id, Job = entry.Job, Description = entry.Description, Company = entry.Company, Status = JobQueue.JobQueueLogStatus.InProcess,
                StartedAt = time.GetUtcNow(), Attempt = entry.AttemptCount, UserName = entry.UserName ?? "SYSTEM",
            };
            context.Add(log);
            await context.SaveChangesAsync(cancellationToken);
            logNo = log.EntryNo;
        }
        await PublishAsync(runtime, entry.Company, new JobQueueEntryStarting(entry.Id, entry.Job, entry.Company, entry.AttemptCount), cancellationToken);

        var started = time.GetUtcNow();
        string? error = null, stack = null;
        var closed = false;
        try
        {
            var job = JobQueue.JobQueueService.Job(runtime.Models.Current, entry);
            JobQueue.JobQueueService.Check(entry, job, parameters);
            var values = parameters.Where(p => p.Value is not null).ToDictionary(p => p.Name, p => p.Value!, StringComparer.OrdinalIgnoreCase);
            var info = new JobQueueEntryInfo(entry.Id, entry.Description ?? job.SourceCaption, entry.AttemptCount, entry.Recurring);
            if (!await RunOnceAsync(runtime, job, job.PerCompany ? entry.Company : null, values, entry.UserId, entry.TimeoutMinutes, info, entry.DebugSessionId, cancellationToken))
                error = Globalization.Translations.T("{0}, who set the entry to ready, does not exist or cannot sign in any more. Set it to ready again.", entry.UserName ?? entry.UserId.ToString()!);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            var inner = ex is AggregateException { InnerExceptions.Count: 1 } aggregate ? aggregate.InnerExceptions[0] : ex;
            closed = inner is SessionClosedException;
            error = inner.Message;
            stack = inner.ToString();
            logger.LogError(ex, "Job queue entry {Entry} ({Job}) failed in {Environment}.", entry.Id, entry.Job, runtime.Name);
        }

        var now = time.GetUtcNow();
        bool retry = false;
        await using (var scope = runtime.CreateScope(scopes))
        {
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
            await using var unit = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
            var context = unit.Context;
            var row = await context.Set<JobQueue.JobQueueEntry>().FirstOrDefaultAsync(e => e.Id == entryId, cancellationToken);
            if (row is not null)
            {
                row.LastRunAt = now;
                row.StartedAt = null;
                if (error is null)
                {
                    if (!row.Recurring)
                        context.Remove(row);
                    else
                    {
                        var zone = JobQueue.JobQueueService.ZoneOf(row, runtime, services.GetService<PlatformOptions>());
                        row.AttemptCount = 0;
                        row.LastError = null;
                        row.NextRunAt = JobQueue.NextRunCalculator.Next(row, now, zone);
                        row.Status = row.NextRunAt is null ? JobQueue.JobQueueStatus.Finished : JobQueue.JobQueueStatus.Ready;
                    }
                }
                else
                    retry = Fail(row, error, now, final: closed);
            }
            var line = await context.Set<JobQueue.JobQueueLogEntry>().FirstAsync(l => l.EntryNo == logNo, cancellationToken);
            line.Status = error is null ? JobQueue.JobQueueLogStatus.Success : JobQueue.JobQueueLogStatus.Error;
            line.EndedAt = now;
            line.ErrorMessage = JobQueue.JobQueueService.Truncate(error, 2048);
            line.ErrorCallStack = stack;
            JobQueue.JobQueueLogWrites.Allowed.Value = true;
            try { await unit.CompleteAsync(cancellationToken); }
            finally { JobQueue.JobQueueLogWrites.Allowed.Value = false; }
        }
        if (error is null)
            await PublishAsync(runtime, entry.Company, new JobQueueEntryFinished(entry.Id, entry.Job, entry.Company, entry.AttemptCount, now - started), cancellationToken);
        else
            await PublishAsync(runtime, entry.Company, new JobQueueEntryFailed(entry.Id, entry.Job, entry.Company, entry.AttemptCount, error, retry), cancellationToken);
    }

    /// <summary>
    /// A failed attempt: if attempts remain, ready after the retry delay; otherwise in error with the message (a recurring
    /// entry in error does not run again until someone sets it to ready). A <paramref name="final"/> failure (someone
    /// closed the run) is not retried. Returns whether it will be retried.
    /// </summary>
    public static bool Fail(JobQueue.JobQueueEntry entry, string error, DateTimeOffset now, bool final = false)
    {
        entry.StartedAt = null;
        entry.LastError = JobQueue.JobQueueService.Truncate(error, 2048);
        if (!final && entry.AttemptCount < entry.MaxAttempts)
        {
            entry.Status = JobQueue.JobQueueStatus.Ready;
            entry.NextRunAt = now.AddSeconds(entry.RerunDelaySeconds);
            return true;
        }
        entry.Status = JobQueue.JobQueueStatus.Error;
        entry.NextRunAt = null;
        return false;
    }

    /// <summary>Publishes a queue event as the system, in the entry's company; a failing subscriber is only logged.</summary>
    private async Task PublishAsync<TEvent>(EnvironmentRuntime runtime, string? company, TEvent e, CancellationToken cancellationToken) where TEvent : DotFoundry.Events.IIntegrationEvent
    {
        if (!runtime.Models.Current.SubscribersOf(typeof(TEvent)).Any()) return;
        try
        {
            await using var scope = runtime.CreateScope(scopes, company);
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
            await using var unit = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
            await using (var execution = ExtensionExecution.Begin(unit.Context, scope.ServiceProvider, runtime.Services))
                await scope.ServiceProvider.GetRequiredService<DotFoundry.Events.IEventPublisher>().PublishAsync(e, cancellationToken);
            await unit.CompleteAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "A subscriber of {Event} failed.", typeof(TEvent).Name);
        }
    }

    /// <summary>Runs the job once; false if whoever enqueued it no longer exists or cannot sign in (it does not run).</summary>
    private async Task<bool> RunOnceAsync(EnvironmentRuntime runtime, JobMetadata job, string? company, Dictionary<string, string> parameters, Guid? userId,
        int timeoutMinutes, JobQueueEntryInfo? entry, Guid? debugSession, CancellationToken cancellationToken)
    {
        await using var scope = runtime.CreateScope(scopes, company);
        if (userId is { } id && id != Guid.Empty
            && !await scope.ServiceProvider.GetRequiredService<Security.IUserImpersonation>().ImpersonateAsync(id, cancellationToken))
        {
            logger.LogWarning("Job {Job} was queued by {User}, who does not exist or cannot sign in any more; skipped.", job.Id, id);
            return false;
        }
        // The run is a session of its own for debugging: "next job run" names the job id or the queue entry id.
        var origin = scope.ServiceProvider.GetService<Debugging.ExecutionOrigin>();
        if (origin is not null && scope.ServiceProvider.GetService<Debugging.SessionRegistry>() is { } sessions)
            origin.BeginJob(sessions, runtime, scope.ServiceProvider.GetRequiredService<ICurrentUser>(),
                entry is null ? [job.Id] : [job.Id, entry.Id.ToString()], debugSession, entry?.Description ?? job.Id, time);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, origin?.Closed ?? CancellationToken.None);
        var model = runtime.Models.Current;
        using var telemetry = Telemetry.TelemetryContext.Enter(scope.ServiceProvider, model, job.Extension, job.Id);
        var started = time.GetTimestamp();
        try
        {
            var retries = Math.Max(0, services.GetService<PlatformOptions>()?.JobTransientRetries ?? 2);
            for (var retry = 0; ; retry++)
            {
                try
                {
                    var ran = await RunJobAsync(runtime, job, company, parameters, timeoutMinutes, entry, scope, stopping.Token);
                    if (ran)
                        JobSignal(telemetry, job, entry, time.GetElapsedTime(started), null);
                    return ran;
                }
                catch (TransientJobFailure failure) when (retry < retries && !stopping.IsCancellationRequested)
                {
                    // Another session held the same rows: nothing of this run was saved, so it runs again from the start
                    // without using one of the entry's attempts.
                    UserErrors.LockSignal(failure.InnerException!);
                    logger.LogWarning(failure.InnerException, "Job {Job} hit a transient database error in {Environment}; running it again ({Retry} of {Retries}). ({Code})",
                        job.Id, runtime.Name, retry + 1, retries, ResilienceErrors.JobRetried);
                    await Task.Delay(TransientDelays[Math.Min(retry, TransientDelays.Length - 1)], time, stopping.Token);
                }
                catch (TransientJobFailure failure)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure.InnerException!);
                    throw;
                }
            }
        }
        catch (Exception) when (origin?.Info?.ClosedBy is not null && !cancellationToken.IsCancellationRequested)
        {
            // Whatever the cancellation surfaced as: the entry and its log say who stopped the run.
            var stopped = new SessionClosedException(Globalization.Translations.T("{0} closed this job run; what it had not saved was discarded. ({1})", origin.Info.ClosedBy, Debugging.SessionErrors.Closed));
            JobSignal(telemetry, job, entry, time.GetElapsedTime(started), stopped);
            throw stopped;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            JobSignal(telemetry, job, entry, time.GetElapsedTime(started), ex);
            throw;
        }
        finally
        {
            origin?.End();
        }
    }

    /// <summary>Telemetry of a finished (<c>DFT0005</c>) or failed (<c>DFT0006</c>) run; the error message goes to the instance only.</summary>
    private static void JobSignal(Telemetry.TelemetryContext? telemetry, JobMetadata job, JobQueueEntryInfo? entry, TimeSpan elapsed, Exception? error)
    {
        if (telemetry is null) return;
        var dimensions = new Dictionary<string, string>
        {
            ["job"] = job.Id,
            ["durationMs"] = ((long)elapsed.TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (entry is not null)
        {
            dimensions["entryId"] = entry.Id.ToString();
            dimensions["attempt"] = entry.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        if (error is null)
        {
            telemetry.Hub.Emit(new Telemetry.TelemetryEvent(Telemetry.TelemetrySignals.JobFinished, $"Job {job.Id} finished in {elapsed.TotalSeconds:0.0} s.")
            {
                Extension = job.Extension,
                Dimensions = dimensions,
            });
            return;
        }
        var inner = error is AggregateException { InnerExceptions.Count: 1 } aggregate ? aggregate.InnerExceptions[0] : error;
        var (_, stack) = Telemetry.ExtensionTelemetry.ExtensionFrames(telemetry.Model, inner);
        dimensions["exceptionType"] = inner.GetType().FullName ?? inner.GetType().Name;
        dimensions["codes"] = Telemetry.ExtensionTelemetry.CodesIn(inner.Message);
        if (stack.Length > 0) dimensions["stack"] = stack;
        telemetry.Hub.Emit(new Telemetry.TelemetryEvent(Telemetry.TelemetrySignals.JobFailed, $"Job {job.Id} failed after {elapsed.TotalSeconds:0.0} s.", DotFoundry.Telemetry.TelemetrySeverity.Error)
        {
            Extension = job.Extension,
            Dimensions = dimensions,
            InstanceOnly = new Dictionary<string, string> { ["error.message"] = inner.Message },
        });
    }

    /// <summary>The waits before each repeat of a run that hit a transient database failure.</summary>
    private static readonly TimeSpan[] TransientDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)];

    /// <summary>A run that failed on a transient database error before committing anything: it can run again.</summary>
    private sealed class TransientJobFailure(Exception inner) : Exception(inner.Message, inner);

    private async Task<bool> RunJobAsync(EnvironmentRuntime runtime, JobMetadata job, string? company, Dictionary<string, string> parameters,
        int timeoutMinutes, JobQueueEntryInfo? entry, AsyncServiceScope scope, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (timeoutMinutes > 0)
            timeout.CancelAfter(TimeSpan.FromMinutes(timeoutMinutes));
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        await using var unit = await UnitOfWorkScope.BeginAsync(factory, timeout.Token);
        await using var execution = ExtensionExecution.Begin(unit.Context, scope.ServiceProvider, runtime.Services);
        var instance = (IJob)execution.CreateInstance(job.ClrType);
        var user = scope.ServiceProvider.GetRequiredService<ICurrentUser>();
        logger.LogInformation("Job {Job} starting in {Environment}/{Company} as {User}.", job.Id, runtime.Name, company ?? "(environment)", user.DisplayName);
        try
        {
            // The job runs with the enqueuer's permissions (or the system's) plus the indirect ones it declares.
            var frame = execution.EnterCode(job.ClrType.GetMethod(nameof(IJob.RunAsync)), job.ClrType);
            try
            {
                await instance.RunAsync(new JobContext(execution.Data, user, company, parameters, entry, timeout.Token));
                frame?.Check();
            }
            finally
            {
                frame?.Dispose();
            }
            timeout.Token.ThrowIfCancellationRequested();
            await unit.CompleteAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Job {job.Id} ran for more than {timeoutMinutes} minutes and was cancelled; nothing it did was saved. ({HardeningErrors.JobTimeout})");
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !unit.Context.Committed && TransientErrors.IsTransient(ex))
        {
            throw new TransientJobFailure(ex);
        }
        logger.LogInformation("Job {Job} finished.", job.Id);
        return true;
    }

    internal static async Task<List<string>> CompaniesAsync(EnvironmentRuntime runtime, CancellationToken cancellationToken)
    {
        await using var context = runtime.CreateContext(new EntityHooksInterceptor(new DevelopmentUser(), TimeProvider.System));
        return await context.Set<Company>().AsNoTracking().OrderBy(c => c.Name).Select(c => c.Name).ToListAsync(cancellationToken);
    }
}

/// <summary>
/// Removes from Hangfire the recurring jobs that older versions registered for each cron job: scheduling now lives in the
/// environment's entries. Called at startup; without Hangfire (tests) it does nothing.
/// </summary>
public static class LegacyRecurringJobs
{
    public static int Remove(IServiceProvider services)
    {
        if (services.GetService<JobStorage>() is not { } storage || services.GetService<IRecurringJobManager>() is not { } manager) return 0;
        using var connection = storage.GetConnection();
        var stale = Hangfire.Storage.StorageConnectionExtensions.GetRecurringJobs(connection)
            .Where(j => j.Job?.Type == typeof(ExtensionJobRunner) || j.LoadException is not null && j.Id.Contains(':') && !j.Id.StartsWith("dotfoundry:", StringComparison.Ordinal))
            .Select(j => j.Id).ToList();
        foreach (var id in stale)
            manager.RemoveIfExists(id);
        return stale.Count;
    }
}

/// <summary>
/// The platform's <see cref="IJobScheduler"/>: creates a one-off entry in the environment's job queue, ready now or after
/// the delay, as the acting user, in the current transaction (an action that rolls back leaves no entry). On commit it
/// wakes the dispatcher so it does not wait for the next minute.
/// </summary>
public sealed class HangfireJobScheduler(IServiceProvider services, EnvironmentAccessor session) : IJobScheduler
{
    public Task EnqueueAsync<TJob>(IReadOnlyDictionary<string, string>? parameters = null, string? company = null, CancellationToken cancellationToken = default) where TJob : IJob
        => CreateAsync<TJob>(TimeSpan.Zero, parameters, company, cancellationToken);

    public Task ScheduleAsync<TJob>(TimeSpan delay, IReadOnlyDictionary<string, string>? parameters = null, string? company = null, CancellationToken cancellationToken = default) where TJob : IJob
        => CreateAsync<TJob>(delay < TimeSpan.Zero ? TimeSpan.Zero : delay, parameters, company, cancellationToken);

    private async Task CreateAsync<TJob>(TimeSpan delay, IReadOnlyDictionary<string, string>? parameters, string? company, CancellationToken cancellationToken) where TJob : IJob
    {
        var job = session.Current.Models.Current.FindJob(typeof(TJob))
            ?? throw new InvalidOperationException($"{typeof(TJob).Name} is not a declared job of an installed extension (needs [Job]).");
        var target = job.PerCompany ? company ?? session.CompanyName : null;
        // Who enqueues it (a person or an M2M client); a system process has no id and its job runs as the system.
        var current = services.GetService<ICurrentUser>();
        var user = current?.UserId is { } id && id != Guid.Empty ? id : (Guid?)null;
        if (ExtensionExecution.Current is { } execution)
        {
            new JobQueue.JobQueueService(execution.Db, services).Enqueue(job, target, parameters, delay, user, user is null ? null : current!.DisplayName);
            return;
        }
        var factory = services.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        await using var unit = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
        new JobQueue.JobQueueService(unit.Context, services).Enqueue(job, target, parameters, delay, user, user is null ? null : current!.DisplayName);
        await unit.CompleteAsync(cancellationToken);
    }
}
