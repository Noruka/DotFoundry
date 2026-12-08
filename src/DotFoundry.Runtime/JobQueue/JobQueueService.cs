using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Jobs;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.JobQueue;

/// <summary>Host job queue settings (section <c>DotFoundry:JobQueue</c>, all with defaults).</summary>
public sealed class JobQueueOptions
{
    public const string Section = "DotFoundry:JobQueue";

    /// <summary>How often the dispatcher looks for due entries (besides whenever one is committed).</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Maximum entries claimed per pass and environment.</summary>
    public int BatchSize { get; set; } = 50;

    /// <summary>Days the run log is kept.</summary>
    public int LogRetentionDays { get; set; } = 30;

    /// <summary>Margin over an entry's timeout before it is considered crashed if still in process.</summary>
    public TimeSpan StuckGrace { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>Job queue runtime errors (range DF0260–DF0269; compiler errors are in MetadataErrorCodes).</summary>
public static class JobQueueErrors
{
    /// <summary>The entry cannot run: its job is not installed, the company is missing or not expected, or a required parameter is missing.</summary>
    public const string EntryNotRunnable = "DF0263";

    /// <summary>The entry does not exist (<c>IJobQueue</c>).</summary>
    public const string EntryNotFound = "DF0264";
}

/// <summary>
/// Job queue operations on a unit of work: create an entry, set it to ready, on hold or run now, with the usual checks.
/// Used by its pages, <see cref="IJobQueue"/>, <see cref="IJobScheduler"/> and install-time seeding. Waking the
/// dispatcher happens when the transaction commits.
/// </summary>
public sealed class JobQueueService(PlatformDbContext db, IServiceProvider services) : IJobQueue
{
    private EnvironmentRuntime Runtime => services.GetRequiredService<EnvironmentAccessor>().Current;
    private TimeProvider Time => services.GetService<TimeProvider>() ?? TimeProvider.System;

    public async Task<Guid> CreateAsync<TJob>(JobQueueEntryOptions options, CancellationToken cancellationToken = default) where TJob : IJob
    {
        var job = db.Metadata.Jobs.FirstOrDefault(j => j.ClrType == typeof(TJob))
            ?? throw new PlatformException(T("{0} is not a declared job of an installed extension (it needs [Job]).", typeof(TJob).Name) + $" ({JobQueueErrors.EntryNotRunnable})");
        var company = job.PerCompany ? options.Company ?? services.GetService<ICompanyContext>()?.CompanyName : null;
        var entry = New(job, company);
        entry.Description = options.Description ?? entry.Description;
        entry.Recurring = options.Recurring;
        entry.RunOn = options.Days;
        entry.StartingTime = options.StartingTime;
        entry.EndingTime = options.EndingTime;
        entry.MinutesBetweenRuns = Math.Max(0, options.MinutesBetweenRuns);
        entry.Cron = options.Cron;
        entry.TimeZone = options.TimeZone;
        entry.EarliestStartAt = options.EarliestStartAt;
        entry.ExpiresAt = options.ExpiresAt;
        entry.MaxAttempts = Math.Max(1, options.MaxAttempts ?? entry.MaxAttempts);
        entry.RerunDelaySeconds = Math.Max(0, options.RerunDelaySeconds ?? entry.RerunDelaySeconds);
        entry.TimeoutMinutes = Math.Max(0, options.TimeoutMinutes ?? entry.TimeoutMinutes);
        entry.Category = options.Category ?? entry.Category;
        var parameters = Parameters(job, entry.Id, options.Parameters);
        await EnsureCategoryAsync(db, entry.Category, cancellationToken);
        db.Add(entry);
        db.AddRange(parameters);
        if (!options.OnHold)
            Ready(entry, job, parameters, Now, Zone(entry), services.GetService<ICurrentUser>());
        WakeOnCommit();
        return entry.Id;
    }

    public async Task SetReadyAsync(Guid entryId, CancellationToken cancellationToken = default)
    {
        var entry = await FindAsync(entryId, cancellationToken);
        var parameters = await db.Set<JobQueueParameter>().Where(p => p.EntryId == entryId).ToListAsync(cancellationToken);
        Ready(entry, Job(db.Metadata, entry), parameters, Now, Zone(entry), services.GetService<ICurrentUser>());
        WakeOnCommit();
    }

    public async Task SetOnHoldAsync(Guid entryId, CancellationToken cancellationToken = default)
        => OnHold(await FindAsync(entryId, cancellationToken));

    public async Task RunNowAsync(Guid entryId, CancellationToken cancellationToken = default)
    {
        var entry = await FindAsync(entryId, cancellationToken);
        var parameters = await db.Set<JobQueueParameter>().Where(p => p.EntryId == entryId).ToListAsync(cancellationToken);
        RunNow(entry, Job(db.Metadata, entry), parameters, Now, services.GetService<ICurrentUser>());
        WakeOnCommit();
    }

    /// <summary>
    /// A one-off run from <see cref="IJobScheduler"/>: ready after <paramref name="delay"/>, as the enqueuer
    /// (<paramref name="userId"/>), with its parameters and company.
    /// </summary>
    public Guid Enqueue(JobMetadata job, string? company, IReadOnlyDictionary<string, string>? parameters, TimeSpan delay, Guid? userId, string? userName)
    {
        var entry = New(job, company);
        entry.Status = JobQueueStatus.Ready;
        entry.NextRunAt = Now + delay;
        entry.UserId = userId;
        entry.UserName = Truncate(userName, 100);
        entry.DebugSessionId = Extensibility.ExtensionExecution.Current?.Debug?.Capture.SessionId;
        db.Add(entry);
        db.AddRange(Parameters(job, entry.Id, parameters));
        WakeOnCommit();
        return entry.Id;
    }

    private DateTimeOffset Now => Time.GetUtcNow();

    private TimeZoneInfo Zone(JobQueueEntry entry) => ZoneOf(entry, Runtime, services.GetService<PlatformOptions>());

    private async Task<JobQueueEntry> FindAsync(Guid id, CancellationToken cancellationToken)
        => await db.Set<JobQueueEntry>().FirstOrDefaultAsync(e => e.Id == id, cancellationToken)
           ?? throw new PlatformException(T("The job queue entry {0} does not exist.", id) + $" ({JobQueueErrors.EntryNotFound})");

    private void WakeOnCommit()
    {
        if (services.GetService<JobQueueDispatcher>() is { } dispatcher)
            db.OnCommitted(dispatcher.Wake);
    }

    // ---- Shared by pages, seeding and execution ----

    /// <summary>A new on-hold entry for the job with the <c>[Job]</c> values.</summary>
    public static JobQueueEntry New(JobMetadata job, string? company) => new()
    {
        Id = Guid.CreateVersion7(),
        Job = job.Id,
        Description = Truncate(job.SourceCaption, 250),
        Company = job.PerCompany ? company : null,
        Status = JobQueueStatus.OnHold,
        MaxAttempts = job.MaxAttempts,
        RerunDelaySeconds = job.RerunDelaySeconds,
        TimeoutMinutes = job.TimeoutMinutes,
        Category = job.Category,
    };

    /// <summary>The parameter rows: the declared ones (empty if not supplied) plus any supplied undeclared ones.</summary>
    public static List<JobQueueParameter> Parameters(JobMetadata job, Guid entryId, IReadOnlyDictionary<string, string>? values)
    {
        var rows = job.Parameters.Select(p => new JobQueueParameter
        {
            EntryId = entryId,
            Name = p.Name,
            Value = values?.FirstOrDefault(v => v.Key.Equals(p.Name, StringComparison.OrdinalIgnoreCase)).Value,
            Hint = Hint(p),
        }).ToList();
        foreach (var (name, value) in values ?? new Dictionary<string, string>())
            if (!rows.Any(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                rows.Add(new JobQueueParameter { EntryId = entryId, Name = Truncate(name, 50)!, Value = value });
        return rows;
    }

    /// <summary>What is shown for a declared parameter: required flag and description.</summary>
    public static string? Hint(JobParameterMetadata parameter)
        => Truncate(parameter.Required ? (parameter.Description is { Length: > 0 } d ? $"{T("Required")}. {d}" : T("Required")) : parameter.Description, 250);

    /// <summary>The entry's job in the model, or an error explaining it is not installed.</summary>
    public static JobMetadata Job(MetadataModel model, JobQueueEntry entry)
        => model.Jobs.FirstOrDefault(j => j.Id.Equals(entry.Job, StringComparison.OrdinalIgnoreCase))
           ?? throw new PlatformException(T("The job {0} is not declared by any installed extension.", entry.Job) + $" ({JobQueueErrors.EntryNotRunnable})");

    /// <summary>
    /// What prevents setting it to ready or running it: the job not installed, no company on a per-company job (or one on a
    /// per-environment job), a recurring entry without days or cron, a malformed cron, an unknown time zone or an empty
    /// required parameter.
    /// </summary>
    public static void Check(JobQueueEntry entry, JobMetadata job, IEnumerable<JobQueueParameter> parameters)
    {
        void Fail(string message) => throw new PlatformException(message + $" ({JobQueueErrors.EntryNotRunnable})");
        if (job.PerCompany && string.IsNullOrWhiteSpace(entry.Company))
            Fail(T("The job {0} runs per company: choose the company of the entry.", job.Id));
        if (!job.PerCompany && !string.IsNullOrWhiteSpace(entry.Company))
            Fail(T("The job {0} runs once for the environment: leave the company empty.", job.Id));
        if (entry.Recurring && string.IsNullOrWhiteSpace(entry.Cron) && entry.RunOn == JobQueueDays.None)
            Fail(T("Mark at least one day for a recurring entry, or give it a cron expression."));
        if (!string.IsNullOrWhiteSpace(entry.Cron) && NextRunCalculator.Parse(entry.Cron) is null)
            Fail(T("'{0}' is not a cron expression of five fields (minute hour day month weekday).", entry.Cron));
        if (!string.IsNullOrWhiteSpace(entry.TimeZone) && UserTimeZone.Find(entry.TimeZone) is null)
            Fail(T("'{0}' is not a time zone.", entry.TimeZone));
        var missing = job.Parameters.Where(p => p.Required && !parameters.Any(v => v.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(v.Value)))
            .Select(p => p.Name).ToList();
        if (missing.Count > 0)
            Fail(T("Fill in the required parameters: {0}.", string.Join(", ", missing)));
    }

    /// <summary>Sets it to ready: checks, computes the next run, resets attempts and assigns it to the acting user.</summary>
    public static void Ready(JobQueueEntry entry, JobMetadata job, IEnumerable<JobQueueParameter> parameters, DateTimeOffset now, TimeZoneInfo zone, ICurrentUser? user)
    {
        if (entry.Status == JobQueueStatus.InProcess)
            throw new PlatformException(T("The entry is running; wait until it finishes."));
        Check(entry, job, parameters);
        var next = NextRunCalculator.Next(entry, now.AddSeconds(-1), zone)
            ?? throw new PlatformException(T("The entry has expired: there is no run before {0}.", entry.ExpiresAt!) + $" ({JobQueueErrors.EntryNotRunnable})");
        entry.Status = JobQueueStatus.Ready;
        entry.NextRunAt = next;
        entry.AttemptCount = 0;
        entry.LastError = null;
        Assign(entry, user);
    }

    public static void OnHold(JobQueueEntry entry)
    {
        if (entry.Status == JobQueueStatus.InProcess)
            throw new PlatformException(T("The entry is running; wait until it finishes."));
        entry.Status = JobQueueStatus.OnHold;
        entry.NextRunAt = null;
    }

    /// <summary>An immediate run without changing the schedule: ready for now.</summary>
    public static void RunNow(JobQueueEntry entry, JobMetadata job, IEnumerable<JobQueueParameter> parameters, DateTimeOffset now, ICurrentUser? user)
    {
        if (entry.Status == JobQueueStatus.InProcess)
            throw new PlatformException(T("The entry is running; wait until it finishes."));
        Check(entry, job, parameters);
        entry.Status = JobQueueStatus.Ready;
        entry.NextRunAt = now;
        entry.AttemptCount = 0;
        entry.LastError = null;
        Assign(entry, user);
    }

    private static void Assign(JobQueueEntry entry, ICurrentUser? user)
    {
        // The job runs as whoever sets it to ready; a system process has no id and runs as the system.
        entry.UserId = user?.UserId is { } id && id != Guid.Empty ? id : null;
        entry.UserName = entry.UserId is null ? null : Truncate(user!.DisplayName, 100);
    }

    /// <summary>The time zone of the entry's times: its own, the environment's, the platform's or UTC.</summary>
    public static TimeZoneInfo ZoneOf(JobQueueEntry entry, EnvironmentRuntime? runtime, PlatformOptions? options)
        => UserTimeZone.Find(entry.TimeZone) ?? UserTimeZone.Find(runtime?.TimeZone) ?? UserTimeZone.Find(options?.TimeZone) ?? TimeZoneInfo.Utc;

    /// <summary>Creates the category if it does not exist (the one from a <c>[Job(Category)]</c>).</summary>
    public static async Task EnsureCategoryAsync(PlatformDbContext db, string? category, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(category)) return;
        if (db.ChangeTracker.Entries<JobQueueCategory>().Any(e => e.Entity.Code == category)) return;
        if (!await db.Set<JobQueueCategory>().AnyAsync(c => c.Code == category, cancellationToken))
            db.Add(new JobQueueCategory { Code = category, Description = category });
    }

    public static string? Truncate(string? text, int length) => text is { } t && t.Length > length ? t[..length] : text;
}

/// <summary>
/// Entries created on install: for each <c>[Job(Cron)]</c>, a ready recurring entry with that cron in UTC (one per company
/// for per-company jobs), unless one has already been seeded for that job and company; later changes by the administrator
/// are never overwritten. Entries for jobs no longer in the model (uninstalled extension) are put on hold.
/// </summary>
public static class JobQueueSeeder
{
    public static async Task SyncAsync(IDbContextFactory<PlatformDbContext> factory, MetadataModel model, IReadOnlyList<string> companies, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await using var unit = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
        var context = unit.Context;
        if (context.Metadata.FindTable(typeof(JobQueueEntry)) is null) return;
        var entries = await context.Set<JobQueueEntry>().ToListAsync(cancellationToken);
        var jobs = model.Jobs.ToDictionary(j => j.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var job in model.Jobs.Where(j => j.Cron is not null))
        {
            foreach (var company in job.PerCompany ? companies.Select(c => (string?)c) : [null])
            {
                if (entries.Any(e => e.Seeded && e.Job.Equals(job.Id, StringComparison.OrdinalIgnoreCase) && e.Company == company)) continue;
                var entry = JobQueueService.New(job, company);
                entry.Recurring = true;
                entry.Cron = job.Cron;
                entry.TimeZone = "UTC";
                entry.Seeded = true;
                entry.Status = JobQueueStatus.Ready;
                entry.NextRunAt = NextRunCalculator.Next(entry, now, TimeZoneInfo.Utc);
                await JobQueueService.EnsureCategoryAsync(context, entry.Category, cancellationToken);
                context.Add(entry);
                context.AddRange(JobQueueService.Parameters(job, entry.Id, null));
            }
        }
        foreach (var entry in entries.Where(e => !jobs.ContainsKey(e.Job) && e.Status is JobQueueStatus.Ready or JobQueueStatus.Error))
        {
            entry.Status = JobQueueStatus.OnHold;
            entry.NextRunAt = null;
            entry.LastError = JobQueueService.Truncate(T("The extension of the job {0} is not installed.", entry.Job), 2048);
        }
        await unit.CompleteAsync(cancellationToken);
    }
}
