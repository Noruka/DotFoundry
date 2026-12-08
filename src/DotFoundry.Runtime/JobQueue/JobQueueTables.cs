using System.ComponentModel.DataAnnotations;
using DotFoundry.Jobs;
using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Platform;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.JobQueue;

// The environment's job queue: entries the administrator creates, pauses, schedules and reruns, their parameters, the
// log of each run and the categories. All are environment-wide (DataPerCompany = false): an entry stores the company in
// a column (empty for a per-environment job). The table is the source of truth; Hangfire only runs what the dispatcher
// takes from it. See docs/runtime.md, "Job queue".

/// <summary>The status of a queue entry.</summary>
public enum JobQueueStatus
{
    [Style(FieldStyle.StandardAccent)] Ready,
    [Caption("In Process"), Style(FieldStyle.Ambiguous)] InProcess,
    [Style(FieldStyle.Unfavorable)] Error,
    [Caption("On Hold"), Style(FieldStyle.Subordinate)] OnHold,
    [Style(FieldStyle.Favorable)] Finished,
}

/// <summary>The outcome of a run in the log.</summary>
public enum JobQueueLogStatus
{
    [Caption("In Process"), Style(FieldStyle.Ambiguous)] InProcess,
    [Style(FieldStyle.Favorable)] Success,
    [Style(FieldStyle.Unfavorable)] Error,
}

/// <summary>
/// A queue entry: which job, in which company, when (once, recurring by days, window and minutes, or by cron) and with
/// how many attempts. Created by the administrator (on hold), by an extension install from <c>[Job(Cron)]</c>
/// (ready, <see cref="Seeded"/>), or by <see cref="IJobQueue"/> or <see cref="IJobScheduler"/> (one-off).
/// </summary>
[Table("job_queue_entry", DataPerCompany = false), Caption("Job Queue Entry"), NoChangeLog]
[Index(nameof(Status), nameof(NextRunAt))]
public class JobQueueEntry : TableEntity
{
    [Key, Field("id"), Caption("Id")]
    public Guid Id { get; set; }

    /// <summary>The job, as <c>extension:name</c> (<c>fabrikam.vehicles:add-daily-mileage</c>).</summary>
    [MaxLength(250)]
    [TableRelation(typeof(JobDefinition), DisplayField = nameof(JobDefinition.Caption))]
    [Field("job"), Caption("Job")]
    public string Job { get; set; } = string.Empty;

    [MaxLength(250)]
    [Field("description"), Caption("Description")]
    public string? Description { get; set; }

    /// <summary>The company for a per-company job; empty for a per-environment job.</summary>
    [MaxLength(30)]
    [TableRelation(typeof(Company), OnDelete = RelationDelete.Cascade)]
    [Field("company"), Caption("Company")]
    public string? Company { get; set; }

    [Field("status"), Caption("Status")]
    public JobQueueStatus Status { get; set; } = JobQueueStatus.OnHold;

    /// <summary>Without recurrence it runs once and the entry is deleted after a successful run (the log remains).</summary>
    [Field("recurring"), Caption("Recurring")]
    public bool Recurring { get; set; }

    [Field("run_on"), Caption("Run On")]
    public JobQueueDays RunOn { get; set; } = JobQueueDays.All;

    [Field("starting_time"), Caption("Starting Time")]
    public TimeOnly? StartingTime { get; set; }

    [Field("ending_time"), Caption("Ending Time")]
    public TimeOnly? EndingTime { get; set; }

    /// <summary>0: once a day, at the start time.</summary>
    [MinValue(0)]
    [Field("minutes_between_runs"), Caption("Minutes between Runs")]
    public int MinutesBetweenRuns { get; set; }

    /// <summary>Advanced alternative: when set, it overrides days, window and minutes.</summary>
    [MaxLength(100)]
    [Field("cron"), Caption("Cron Expression")]
    public string? Cron { get; set; }

    /// <summary>IANA time zone of the times; empty means the environment's.</summary>
    [MaxLength(64)]
    [TableRelation(typeof(PlatformTimeZone), DisplayField = nameof(PlatformTimeZone.Name))]
    [Field("time_zone"), Caption("Time Zone")]
    public string? TimeZone { get; set; }

    [Field("earliest_start_at"), Caption("Earliest Start")]
    public DateTimeOffset? EarliestStartAt { get; set; }

    [Field("expires_at"), Caption("Expires At")]
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>When it is due; computed by the platform when set to ready and after each run.</summary>
    [Field("next_run_at"), Caption("Next Run")]
    public DateTimeOffset? NextRunAt { get; set; }

    [MinValue(1)]
    [Field("max_attempts"), Caption("Maximum Attempts")]
    public int MaxAttempts { get; set; } = 1;

    [MinValue(0)]
    [Field("rerun_delay_seconds"), Caption("Rerun Delay (sec.)")]
    public int RerunDelaySeconds { get; set; } = 60;

    /// <summary>Attempts of the current run; reset to 0 after a success and when set to ready.</summary>
    [Field("attempt_count"), Caption("Attempts")]
    public int AttemptCount { get; set; }

    /// <summary>Minutes a run may take; 0 means no limit.</summary>
    [MinValue(0)]
    [Field("timeout_minutes"), Caption("Timeout (min.)")]
    public int TimeoutMinutes { get; set; } = 60;

    [MaxLength(20)]
    [TableRelation(typeof(JobQueueCategory), DisplayField = nameof(JobQueueCategory.Description))]
    [Field("category"), Caption("Category")]
    public string? Category { get; set; }

    /// <summary>Who last set it to ready (or enqueued it): the job runs as that person; empty means as the system.</summary>
    [Field("user_id"), Caption("User Id")]
    public Guid? UserId { get; set; }

    [MaxLength(100)]
    [Field("user_name"), Caption("User")]
    public string? UserName { get; set; }

    /// <summary>The debug session that was recording whoever enqueued it: its run is recorded by the same session while it is open.</summary>
    [Field("debug_session_id"), Caption("Debug Session")]
    public Guid? DebugSessionId { get; set; }

    [Field("started_at"), Caption("Started At")]
    public DateTimeOffset? StartedAt { get; set; }

    [Field("last_run_at"), Caption("Last Run")]
    public DateTimeOffset? LastRunAt { get; set; }

    [MaxLength(2048)]
    [Field("last_error"), Caption("Last Error")]
    public string? LastError { get; set; }

    /// <summary>Created by the extension install from <c>[Job(Cron = …)]</c>.</summary>
    [Field("seeded"), Caption("Created by Installation")]
    public bool Seeded { get; set; }

    public override void OnInsert()
    {
        if (Id == Guid.Empty) Id = Guid.CreateVersion7();
    }

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(Cron) && !string.IsNullOrWhiteSpace(Cron) && NextRunCalculator.Parse(Cron) is null)
            throw new FieldValidationException(fieldName, T("'{0}' is not a cron expression of five fields (minute hour day month weekday).", Cron));
        if (fieldName == nameof(TimeZone) && !string.IsNullOrWhiteSpace(TimeZone) && UserTimeZone.Find(TimeZone) is null)
            throw new FieldValidationException(fieldName, T("'{0}' is not a time zone.", TimeZone));
    }
}

/// <summary>An entry parameter: the name and the text value <c>JobContext.Parameters</c> receives.</summary>
[Table("job_queue_parameter", DataPerCompany = false), Caption("Job Queue Parameter"), NoChangeLog]
public class JobQueueParameter : TableEntity
{
    [Key]
    [TableRelation(typeof(JobQueueEntry), OnDelete = RelationDelete.Cascade)]
    [Field("entry_id"), Caption("Entry Id")]
    public Guid EntryId { get; set; }

    [Key, MaxLength(50)]
    [Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(2048)]
    [Field("value"), Caption("Value")]
    public string? Value { get; set; }

    /// <summary>What <c>[JobParameter]</c> says about the parameter (required, description); filled by the platform.</summary>
    [MaxLength(250)]
    [Field("hint"), Caption("Description")]
    public string? Hint { get; set; }
}

/// <summary>One run of an entry: when it started and ended, how, the attempt, and the error with its stack trace.</summary>
[Table("job_queue_log_entry", DataPerCompany = false), Caption("Job Queue Log Entry"), NoChangeLog]
[Index(nameof(EntryId))]
public class JobQueueLogEntry : TableEntity
{
    [Key, AutoIncrement]
    [Field("entry_no"), Caption("Entry No.")]
    public int EntryNo { get; set; }

    /// <summary>The entry (no foreign key: the log remains when a one-off entry is deleted).</summary>
    [Field("entry_id"), Caption("Job Queue Entry Id")]
    public Guid EntryId { get; set; }

    [MaxLength(250)]
    [Field("job"), Caption("Job")]
    public string Job { get; set; } = string.Empty;

    [MaxLength(250)]
    [Field("description"), Caption("Description")]
    public string? Description { get; set; }

    [MaxLength(30)]
    [Field("company"), Caption("Company")]
    public string? Company { get; set; }

    [Field("status"), Caption("Status")]
    public JobQueueLogStatus Status { get; set; }

    [Field("started_at"), Caption("Started At")]
    public DateTimeOffset StartedAt { get; set; }

    [Field("ended_at"), Caption("Ended At")]
    public DateTimeOffset? EndedAt { get; set; }

    [Field("attempt"), Caption("Attempt")]
    public int Attempt { get; set; }

    [MaxLength(100)]
    [Field("user_name"), Caption("User")]
    public string? UserName { get; set; }

    [MaxLength(2048)]
    [Field("error_message"), Caption("Error Message")]
    public string? ErrorMessage { get; set; }

    [Field("error_call_stack"), Caption("Error Call Stack")]
    public string? ErrorCallStack { get; set; }

    public override void OnModify() => Guard();

    public override void OnDelete() => Guard();

    // Only the platform writes the log; it cannot be changed or deleted from the UI (retention uses SQL).
    private void Guard()
    {
        if (JobQueueLogWrites.Allowed.Value) return;
        throw new PlatformException(T("Job queue log entries are written by the platform and cannot be changed."));
    }
}

/// <summary>Lets the platform close log lines (otherwise they are read-only).</summary>
internal static class JobQueueLogWrites
{
    public static readonly AsyncLocal<bool> Allowed = new();
}

/// <summary>A queue category: two entries of the same category never run at the same time.</summary>
[Table("job_queue_category", DataPerCompany = false), Caption("Job Queue Category")]
public class JobQueueCategory : TableEntity
{
    [Key, MaxLength(20), NotBlank]
    [Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("description"), Caption("Description")]
    public string? Description { get; set; }

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(Code) && Code.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(Code, "^[A-Z0-9][A-Z0-9-]{0,19}$"))
            throw new FieldValidationException(fieldName, T("A category is upper-case letters, digits and hyphens."));
    }
}

/// <summary>
/// A job declared by an extension installed in the environment (virtual table over the model): what is picked in an
/// entry's *Job* field.
/// </summary>
[Table("job_definition", Type = TableType.Virtual), Caption("Job")]
public class JobDefinition : TableEntity
{
    [Key, MaxLength(250)]
    [Field("id"), Caption("Job")]
    public string Id { get; set; } = string.Empty;

    [MaxLength(250)]
    [Field("caption"), Caption("Caption")]
    public string Caption { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("extension"), Caption("Extension")]
    public string ExtensionId { get; set; } = string.Empty;

    [Field("per_company"), Caption("Per Company")]
    public bool PerCompany { get; set; }

    [MaxLength(100)]
    [Field("cron"), Caption("Default Cron")]
    public string? Cron { get; set; }

    [MaxLength(500)]
    [Field("parameters"), Caption("Parameters")]
    public string? Parameters { get; set; }
}
