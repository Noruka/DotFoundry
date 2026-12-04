using DotFoundry.Extensions;
using DotFoundry.Tables;

namespace DotFoundry.Jobs;

/// <summary>
/// Declares an <see cref="IJob"/> class as a job queue job. The job queue is an environment table (*Job Queue Entries*)
/// managed by the administrator: with <see cref="Cron"/>, installing the extension creates a scheduled entry (one per
/// company if <see cref="PerCompany"/>) that the administrator then owns (an upgrade with a different cron does not
/// overwrite it; uninstalling puts it on hold). Without it, the job only runs when someone creates an entry, from its
/// page, with <see cref="IJobQueue"/> or with <see cref="IJobScheduler"/>. The class is created through dependency
/// injection and runs in its own transaction, in the environment where the extension is installed.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class JobAttribute(string name) : Attribute
{
    /// <summary>Unique name within the extension (letters, digits, hyphens); forms the job id in the queue.</summary>
    public string Name { get; } = name;

    /// <summary>Text shown in the jobs panel.</summary>
    public string? Caption { get; init; }

    /// <summary>
    /// Five-field cron expression (<c>0 2 * * *</c> = every day at 2:00 UTC): the schedule of the entry created when the
    /// extension is installed. It is only the initial value: the administrator changes it on the entry.
    /// </summary>
    public string? Cron { get; init; }

    /// <summary>Whether it runs once per company in the environment (the default) or once per environment, without a company.</summary>
    public bool PerCompany { get; init; } = true;

    /// <summary>
    /// Minutes a run may last (60 by default): after that its token is cancelled and, if it does not finish, it rolls back
    /// and fails (<c>DF0386</c>). Initial value for new queue entries; 0 = no limit.
    /// </summary>
    public int TimeoutMinutes { get; init; } = 60;

    /// <summary>Attempts per run before it ends in error (1 by default: no retries). Initial value for new entries.</summary>
    public int MaxAttempts { get; init; } = 1;

    /// <summary>Seconds between a failed attempt and the next one (60 by default). Initial value for new entries.</summary>
    public int RerunDelaySeconds { get; init; } = 60;

    /// <summary>
    /// Queue category (uppercase letters, digits and hyphens, up to 20): two entries of the same category never run at the
    /// same time. Initial value for new entries; the category is created if it does not exist.
    /// </summary>
    public string? Category { get; init; }
}

/// <summary>
/// A parameter the job understands: the entry card offers it for input and does not allow setting the entry to ready
/// while a required one is missing. Values are text, as in <see cref="JobContext.Parameters"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class JobParameterAttribute(string name) : Attribute
{
    /// <summary>Parameter name (letters, digits, hyphens and underscores, up to 50), unique within the job.</summary>
    public string Name { get; } = name;

    /// <summary>Whether the entry cannot be set to ready without it.</summary>
    public bool Required { get; init; }

    /// <summary>What it means, shown on the card.</summary>
    public string? Description { get; init; }
}

/// <summary>A job queue job. The method receives the context and does its work; if it throws, the run fails and is retried while attempts remain.</summary>
public interface IJob
{
    Task RunAsync(JobContext context);
}

/// <summary>What a job receives: the data (of the company, if it runs per company), who started it, its parameters and the token.</summary>
public sealed class JobContext
{
    public JobContext(IDataContext data, ICurrentUser user, string? company, IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken)
        : this(data, user, company, parameters, null, cancellationToken)
    {
    }

    public JobContext(IDataContext data, ICurrentUser user, string? company, IReadOnlyDictionary<string, string> parameters, JobQueueEntryInfo? entry, CancellationToken cancellationToken)
    {
        Entry = entry;
        Data = data;
        User = user;
        Company = company;
        Parameters = parameters;
        CancellationToken = cancellationToken;
    }

    /// <summary>Queries and changes in the job's transaction; saved when it finishes.</summary>
    public IDataContext Data { get; }

    public ICurrentUser User { get; }

    /// <summary>The company it runs for, or null for a per-environment job.</summary>
    public string? Company { get; }

    /// <summary>The entry's parameters (those enqueued or filled in by the administrator).</summary>
    public IReadOnlyDictionary<string, string> Parameters { get; }

    public CancellationToken CancellationToken { get; }

    /// <summary>The queue entry running it (id, description, attempt, whether it is recurring), or null if it ran directly.</summary>
    public JobQueueEntryInfo? Entry { get; }

    /// <summary>A parameter, or null if it was not passed.</summary>
    public string? Parameter(string name) => Parameters.GetValueOrDefault(name);
}

/// <summary>
/// Enqueues jobs from business code (an action that starts a long process). Injected. Each call creates a one-off entry
/// in the environment's job queue, ready now or after a delay, which runs as the caller and is deleted when it succeeds;
/// to schedule it or choose attempts and category, use <see cref="IJobQueue"/>.
/// </summary>
public interface IJobScheduler
{
    /// <summary>Runs the job as soon as possible, in the current environment and in <paramref name="company"/> (by default, the session's).</summary>
    Task EnqueueAsync<TJob>(IReadOnlyDictionary<string, string>? parameters = null, string? company = null, CancellationToken cancellationToken = default) where TJob : IJob;

    /// <summary>Runs the job after a delay.</summary>
    Task ScheduleAsync<TJob>(TimeSpan delay, IReadOnlyDictionary<string, string>? parameters = null, string? company = null, CancellationToken cancellationToken = default) where TJob : IJob;
}

/// <summary>The queue entry running a job: its id, description, attempt (from 1) and whether it is recurring.</summary>
public sealed record JobQueueEntryInfo(Guid Id, string Description, int Attempt, bool Recurring);

/// <summary>Days of the week a recurring entry may run.</summary>
[Flags]
public enum JobQueueDays
{
    None = 0,
    Monday = 1,
    Tuesday = 2,
    Wednesday = 4,
    Thursday = 8,
    Friday = 16,
    Saturday = 32,
    Sunday = 64,
    Weekdays = Monday | Tuesday | Wednesday | Thursday | Friday,
    All = Weekdays | Saturday | Sunday,
}

/// <summary>
/// A new queue entry created from code (<see cref="IJobQueue.CreateAsync{TJob}"/>). Without recurrence it runs once (at
/// <see cref="EarliestStartAt"/> or right away) and is deleted when it succeeds. With <see cref="Recurring"/>, it runs on
/// <see cref="Days"/> between <see cref="StartingTime"/> and <see cref="EndingTime"/>, every
/// <see cref="MinutesBetweenRuns"/> (0: once a day at <see cref="StartingTime"/>), or by <see cref="Cron"/> if given.
/// Times are in <see cref="TimeZone"/> (IANA; empty: the environment's). Anything not given takes the <c>[Job]</c> value.
/// </summary>
public sealed class JobQueueEntryOptions
{
    public string? Description { get; init; }

    /// <summary>The company for a per-company job (by default, the session's); ignored for a per-environment job.</summary>
    public string? Company { get; init; }

    public IReadOnlyDictionary<string, string>? Parameters { get; init; }

    public bool Recurring { get; init; }

    public JobQueueDays Days { get; init; } = JobQueueDays.All;

    public TimeOnly? StartingTime { get; init; }

    public TimeOnly? EndingTime { get; init; }

    public int MinutesBetweenRuns { get; init; }

    /// <summary>Five-field cron expression; when given, it overrides days, time window and minutes.</summary>
    public string? Cron { get; init; }

    public string? TimeZone { get; init; }

    public DateTimeOffset? EarliestStartAt { get; init; }

    public DateTimeOffset? ExpiresAt { get; init; }

    public int? MaxAttempts { get; init; }

    public int? RerunDelaySeconds { get; init; }

    public int? TimeoutMinutes { get; init; }

    public string? Category { get; init; }

    /// <summary>Whether it starts on hold (the administrator sets it to ready) instead of ready.</summary>
    public bool OnHold { get; init; }
}

/// <summary>
/// The environment's job queue for extension code: create entries and change their status, like the actions on its
/// page. Injected. What it does runs in the caller's transaction.
/// </summary>
public interface IJobQueue
{
    /// <summary>Creates an entry for the job, ready (or on hold with <see cref="JobQueueEntryOptions.OnHold"/>); returns its id.</summary>
    Task<Guid> CreateAsync<TJob>(JobQueueEntryOptions options, CancellationToken cancellationToken = default) where TJob : IJob;

    /// <summary>Sets it to ready: computes the next run and resets the attempts.</summary>
    Task SetReadyAsync(Guid entryId, CancellationToken cancellationToken = default);

    /// <summary>Puts it on hold: it does not run until someone sets it to ready again.</summary>
    Task SetOnHoldAsync(Guid entryId, CancellationToken cancellationToken = default);

    /// <summary>Runs it once right away, without changing its schedule.</summary>
    Task RunNowAsync(Guid entryId, CancellationToken cancellationToken = default);
}

/// <summary>A queue entry starts running (before the job, in its own transaction).</summary>
public sealed record JobQueueEntryStarting(Guid EntryId, string Job, string? Company, int Attempt) : DotFoundry.Events.IIntegrationEvent;

/// <summary>A queue entry finished successfully.</summary>
public sealed record JobQueueEntryFinished(Guid EntryId, string Job, string? Company, int Attempt, TimeSpan Duration) : DotFoundry.Events.IIntegrationEvent;

/// <summary>A queue entry failed; <see cref="WillRetry"/> if it has attempts left.</summary>
public sealed record JobQueueEntryFailed(Guid EntryId, string Job, string? Company, int Attempt, string Error, bool WillRetry) : DotFoundry.Events.IIntegrationEvent;
