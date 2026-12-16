using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Hangfire;
using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Platform;

/// <summary>Status of a background job, as Hangfire shows it.</summary>
public enum JobQueueState
{
    [Style(FieldStyle.Ambiguous)] Scheduled,
    [Style(FieldStyle.StandardAccent)] Enqueued,
    [Style(FieldStyle.Ambiguous)] Processing,
    [Style(FieldStyle.Favorable)] Succeeded,
    [Style(FieldStyle.Unfavorable)] Failed,
}

/// <summary>
/// A platform job (create, copy or delete an environment, validate an extension package, clean up files) as a virtual
/// table. Only for platform administrators, next to the environments.
/// </summary>
[Table("platform_job_queue_entry", Type = TableType.Virtual), Caption("Operation")]
public class PlatformJobQueueEntry : TableEntity
{
    [Key, MaxLength(40), Field("id"), Caption("Id")]
    public string Id { get; set; } = string.Empty;

    [Field("state"), Caption("State")]
    public JobQueueState State { get; set; }

    [MaxLength(40), Field("queue"), Caption("Queue")]
    public string? Queue { get; set; }

    /// <summary>The job's class and method (<c>EnvironmentJobs.CopyAsync</c>).</summary>
    [MaxLength(250), Field("job"), Caption("Job")]
    public string Job { get; set; } = string.Empty;

    /// <summary>The affected environment (the target of a copy); empty if it is platform-wide.</summary>
    [MaxLength(40), Field("environment"), Caption("Environment")]
    public string? Environment { get; set; }

    [Field("at"), Caption("At")]
    public DateTimeOffset? At { get; set; }

    [Field("message"), Caption("Message")]
    public string? Message { get; set; }
}

[Page(UsageCategory.Administration), Caption("Operations"), AdminCenterPage]
public class PlatformBackgroundJobList : ListPage<PlatformJobQueueEntry>
{
    protected override void Build(ListBuilder<PlatformJobQueueEntry> list)
    {
        list.Column(j => j.Id).Width(110);
        list.Column(j => j.State).Control(FieldControl.Badge).Width(130);
        list.Column(j => j.Queue).Width(130);
        list.Column(j => j.Job);
        list.Column(j => j.Environment).Width(160);
        list.Column(j => j.At).Width(170);
        list.Column(j => j.Message);
        list.CardPage<PlatformBackgroundJobCard>();
        list.OrderBy(j => j.At, descending: true);
        list.View("Failed", v => v.Where(j => j.State, "Failed"));
        list.View("Running", v => v.Where(j => j.State, "Enqueued|Processing"));
        list.RefreshWhile(j => j.State is JobQueueState.Enqueued or JobQueueState.Processing);
    }

    [PageAction("Environments", Icon = Icon.Server, Area = ActionArea.Related)]
    public void Environments(ActionContext<PlatformJobQueueEntry> context) => context.Open<PlatformEnvironmentList>();

    [PageAction("Open dashboard", Icon = Icon.ExternalLink, Promoted = true, Permission = "Read", Tooltip = "The Hangfire dashboard, with the details of every job.")]
    public void Dashboard(ActionContext<PlatformJobQueueEntry> context) => context.Hyperlink(PlatformBackgroundJobSource.DashboardPath);
}

[Page, Caption("Operation"), AdminCenterPage]
public class PlatformBackgroundJobCard : CardPage<PlatformJobQueueEntry>
{
    protected override void Build(CardBuilder<PlatformJobQueueEntry> card)
    {
        card.Group("General", g =>
        {
            g.Field(j => j.Id);
            g.Field(j => j.State).Control(FieldControl.Badge);
            g.Field(j => j.Queue);
            g.Field(j => j.Job);
            g.Field(j => j.Environment);
            g.Field(j => j.At);
        });
        card.Group("Error", g => g.Field(j => j.Message).Control(FieldControl.Textarea).FullWidth());
    }

    [PageAction("Open dashboard", Icon = Icon.ExternalLink, Promoted = true, Permission = "Read", Tooltip = "The Hangfire dashboard, with the details of every job.")]
    public void Dashboard(ActionContext<PlatformJobQueueEntry> context) => context.Hyperlink(PlatformBackgroundJobSource.DashboardPath);
}

/// <summary>
/// Platform jobs ("Operations" in the admin center): all of them for platform staff; those of their organizations'
/// environments for an owner. Requeueing or deleting happens in the Hangfire dashboard, which is only for platform staff.
/// </summary>
public sealed class PlatformBackgroundJobSource(JobStorage storage, IAdminCenterAccess access, ICurrentUser user, EnvironmentRegistry registry) : TableSource<PlatformJobQueueEntry>
{
    /// <summary>Where the host mounts the Hangfire dashboard.</summary>
    public const string DashboardPath = "/jobs";

    public override bool CanAccess(ICurrentUser user) => PlatformErrors.Allowed(access, user);

    public override Task<IReadOnlyList<PlatformJobQueueEntry>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var scope = access.Scope(user);
        IReadOnlyList<PlatformJobQueueEntry> result =
        [
            .. HangfireJobs.Read(storage)
                .Where(j => j.Platform)
                .Where(j => scope.IsStaff || j.Environment is { } name && registry.Find(name) is { IsControlPlane: false } environment && scope.Covers(environment.CustomerCode))
                .Select(j => new PlatformJobQueueEntry { Id = j.Id, State = j.State, Queue = j.Queue, Job = j.Job, Environment = j.Environment, At = j.At, Message = j.Message }),
        ];
        return Task.FromResult(result);
    }
}

/// <summary>A Hangfire job with its scope: an environment's (extension job) or the platform's.</summary>
public sealed record HangfireJob(string Id, JobQueueState State, string? Queue, string Job, DateTimeOffset? At, string? Message,
    bool Platform, string? Environment, string? Company);

/// <summary>
/// Reads the most recent jobs in each state through Hangfire's monitoring API and decides who owns each one
/// (<see cref="Classify"/>): only <see cref="ExtensionJobRunner"/> jobs and reports belong to an environment; the rest to the platform.
/// </summary>
public static class HangfireJobs
{
    /// <summary>How many jobs are read per state.</summary>
    public const int PerState = 200;

    public static IReadOnlyList<HangfireJob> Read(JobStorage storage)
    {
        var monitoring = storage.GetMonitoringApi();
        var rows = new List<HangfireJob>();
        foreach (var queue in monitoring.Queues())
            rows.AddRange(monitoring.EnqueuedJobs(queue.Name, 0, PerState).Select(j => Row(j.Key, JobQueueState.Enqueued, j.Value.Job, j.Value.EnqueuedAt, queue: queue.Name)));
        rows.AddRange(monitoring.ScheduledJobs(0, PerState).Select(j => Row(j.Key, JobQueueState.Scheduled, j.Value.Job, j.Value.EnqueueAt)));
        rows.AddRange(monitoring.ProcessingJobs(0, PerState).Select(j => Row(j.Key, JobQueueState.Processing, j.Value.Job, j.Value.StartedAt)));
        rows.AddRange(monitoring.SucceededJobs(0, PerState).Select(j => Row(j.Key, JobQueueState.Succeeded, j.Value.Job, j.Value.SucceededAt)));
        rows.AddRange(monitoring.FailedJobs(0, PerState).Select(j => Row(j.Key, JobQueueState.Failed, j.Value.Job, j.Value.FailedAt, j.Value.ExceptionMessage ?? j.Value.Reason)));
        // A job can appear in two lists while changing state: keep the most recent.
        return [.. rows.GroupBy(r => r.Id).Select(g => g.OrderByDescending(r => r.At).First())];
    }

    /// <summary>
    /// Who owns a job: an extension job belongs to the environment it receives (and the company, if any); creating, copying
    /// and deleting environments, validating packages and the rest belong to the platform, with the affected environment if
    /// any. A job whose class can no longer be loaded (<paramref name="job"/> null) belongs to the platform.
    /// </summary>
    public static (bool Platform, string? Environment, string? Company) Classify(Hangfire.Common.Job? job)
    {
        if (job is null)
            return (true, null, null);
        string? Arg(int index) => index < job.Args.Count ? job.Args[index] as string : null;
        if (job.Type == typeof(ExtensionJobRunner))
            return (false, Arg(0), job.Method.Name == nameof(ExtensionJobRunner.RunAsync) ? Arg(2) : null);
        // A background report belongs to the environment and company where it was requested.
        if (job.Type == typeof(Reports.ReportJobs))
            return (false, Arg(0), Arg(1));
        if (job.Type == typeof(EnvironmentJobs))
            return (true, job.Method.Name == nameof(EnvironmentJobs.CopyAsync) ? Arg(1) : Arg(0), null);
        if (job.Type == typeof(ExtensionValidationJob))
            return (true, Arg(0), null);
        return (true, null, null);
    }

    /// <summary>The displayed name: the extension job's class, or class and method of a platform job.</summary>
    public static string Describe(Hangfire.Common.Job? job, bool platform)
    {
        if (job is null)
            return string.Empty;
        if (!platform && job.Args.Count > 1 && job.Args[1] is string jobId)
            return jobId;
        return $"{job.Type.Name}.{job.Method.Name}";
    }

    private static HangfireJob Row(string id, JobQueueState state, Hangfire.Common.Job? job, DateTime? at, string? message = null, string? queue = null)
    {
        var (platform, environment, company) = Classify(job);
        // Hangfire only stores the queue on the job if it was given when enqueuing; otherwise it is the one from its [Queue] attribute.
        queue ??= job?.Queue ?? job?.Method.GetCustomAttribute<QueueAttribute>()?.Queue;
        return new(id, state, queue, Describe(job, platform),
            at is { } utc ? new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)) : null, message, platform, environment, company);
    }
}
