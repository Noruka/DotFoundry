using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Jobs;
using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Extensions;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.JobQueue;

// Job queue pages: entries (list and card with their parameters), the run log, categories and the installed jobs to
// pick from. Actions "Set Status to Ready", "Set On Hold", "Run Once Now", "Show Error" and "Log Entries". They are
// regular pages over the environment's tables.

[Page(UsageCategory.Administration), Caption("Job Queue Entries")]
public class JobQueueEntryList : ListPage<JobQueueEntry>
{
    protected override void Build(ListBuilder<JobQueueEntry> list)
    {
        list.Column(e => e.Status).Control(FieldControl.Badge).Width(120);
        list.Column(e => e.Job).Width(260);
        list.Column(e => e.Description);
        list.Column(e => e.Company).Width(130);
        list.Column(e => e.Recurring).Width(100);
        list.Column(e => e.NextRunAt).Width(170);
        list.Column(e => e.LastRunAt).Width(170);
        list.Column(e => e.LastError).Width(280);
        list.Column(e => e.Category).Width(120);
        list.CardPage<JobQueueEntryCard>();
        list.OrderBy(e => e.NextRunAt);
        list.View("In error", v => v.Where(e => e.Status, "Error"));
        list.View("On hold", v => v.Where(e => e.Status, "OnHold"));
        list.View("Running", v => v.Where(e => e.Status, "InProcess"));
        list.RefreshWhile(e => e.Status == JobQueueStatus.InProcess);
    }

    [PageAction("Set Status to Ready", Icon = Icon.Play, Promoted = true, Permission = "Modify",
        Tooltip = "Checks the selected entries and puts them in the queue, from their next run.")]
    public Task Ready(IQueryable<JobQueueEntry> selected, ActionContext<JobQueueEntry> context, IServiceProvider services, CancellationToken cancellationToken)
        => JobQueueActions.ForEachAsync(selected, context, services, (queue, id) => queue.SetReadyAsync(id, cancellationToken), count => T("{0} entr(ies) set to ready.", count));

    [PageAction("Set On Hold", Icon = Icon.Pause, Promoted = true, Permission = "Modify", Tooltip = "The selected entries do not run until they are set to ready again.")]
    public Task OnHold(IQueryable<JobQueueEntry> selected, ActionContext<JobQueueEntry> context, IServiceProvider services, CancellationToken cancellationToken)
        => JobQueueActions.ForEachAsync(selected, context, services, (queue, id) => queue.SetOnHoldAsync(id, cancellationToken), count => T("{0} entr(ies) set on hold.", count));

    [PageAction("Run Once Now", Icon = Icon.Zap, Permission = "Modify", Tooltip = "Runs the selected entries once, now, without changing their schedule.")]
    public Task RunNow(IQueryable<JobQueueEntry> selected, ActionContext<JobQueueEntry> context, IServiceProvider services, CancellationToken cancellationToken)
        => JobQueueActions.ForEachAsync(selected, context, services, (queue, id) => queue.RunNowAsync(id, cancellationToken), count => T("{0} entr(ies) queued to run now.", count));

    [PageAction("Log Entries", Icon = Icon.ScrollText, Area = ActionArea.Navigation, Promoted = true, Tooltip = "Every run of the entry, newest first.")]
    public void Log(JobQueueEntry entry, ActionContext<JobQueueEntry> context) => JobQueueActions.Log(entry, context);
}

[Page(DelayedInsert = true), Caption("Job Queue Entry")]
public class JobQueueEntryCard : CardPage<JobQueueEntry>
{
    protected override void Build(CardBuilder<JobQueueEntry> card)
    {
        card.Group("General", g =>
        {
            g.Field(e => e.Job).Help("A job of an installed extension. Its parameters are added below with Add declared parameters.");
            g.Field(e => e.Description);
            g.Field(e => e.Company).Help("The company the job runs in. Empty for a job that runs once for the environment.");
            g.Field(e => e.Category).Help("Two entries of the same category never run at the same time.");
            g.Field(e => e.Status).Control(FieldControl.Badge).ReadOnly().Help("Change it with Set Status to Ready and Set On Hold.");
            g.Field(e => e.UserName).ReadOnly().Help("The job runs as whoever set the entry to ready.");
            g.Field(e => e.Seeded).ReadOnly();
        });
        card.Group("Recurrence", g =>
        {
            g.Field(e => e.Recurring).Help("Without recurrence the entry runs once and is deleted when it succeeds.");
            g.Field(e => e.RunOn).Help("The days it may run.");
            g.Field(e => e.StartingTime).Help("Start of the window of the day. With 0 minutes between runs, the time it runs.");
            g.Field(e => e.EndingTime).Help("End of the window. Earlier than the start, the window crosses midnight.");
            g.Field(e => e.MinutesBetweenRuns).Help("0 runs it once a day, at the starting time.");
            g.Field(e => e.Cron).Help("Advanced: minute hour day month weekday. When given, it overrides days, window and minutes.");
            g.Field(e => e.TimeZone).Help("The time zone of the times above. Empty: the environment's.");
            g.Field(e => e.EarliestStartAt);
            g.Field(e => e.ExpiresAt).Help("After this moment the entry does not run again and is finished.");
            g.Field(e => e.NextRunAt).ReadOnly();
        });
        card.Group("Attempts", g =>
        {
            g.Field(e => e.MaxAttempts).Help("Attempts of each run before the entry stays in error.");
            g.Field(e => e.RerunDelaySeconds).Help("Seconds between a failed attempt and the next.");
            g.Field(e => e.TimeoutMinutes).Help("Minutes a run may last; then it is cancelled and nothing it did is saved. 0 means no limit.");
            g.Field(e => e.AttemptCount).ReadOnly();
            g.Field(e => e.LastRunAt).ReadOnly();
            g.Field(e => e.LastError).ReadOnly().FullWidth();
        });
        card.Part<JobQueueParametersPart>().Caption("Parameters").Link<JobQueueParameter>(p => p.EntryId, e => e.Id);
        card.Editable(e => e.Status != JobQueueStatus.InProcess, "The entry is running; wait until it finishes.");
        card.NewDialog(e => e.Job, e => e.Description, e => e.Company, e => e.Category);
    }

    [PageAction("Set Status to Ready", Icon = Icon.Play, Promoted = true, Permission = "Modify", Enabled = nameof(NotRunning),
        Tooltip = "Checks the entry and puts it in the queue, from its next run.")]
    public Task Ready(JobQueueEntry entry, ActionContext<JobQueueEntry> context, IServiceProvider services, CancellationToken cancellationToken)
        => JobQueueActions.OneAsync(entry, context, services, (queue, id) => queue.SetReadyAsync(id, cancellationToken), T("The entry is ready."));

    [PageAction("Set On Hold", Icon = Icon.Pause, Promoted = true, Permission = "Modify", Enabled = nameof(NotRunning), Tooltip = "The entry does not run until it is set to ready again.")]
    public Task OnHold(JobQueueEntry entry, ActionContext<JobQueueEntry> context, IServiceProvider services, CancellationToken cancellationToken)
        => JobQueueActions.OneAsync(entry, context, services, (queue, id) => queue.SetOnHoldAsync(id, cancellationToken), T("The entry is on hold."));

    [PageAction("Run Once Now", Icon = Icon.Zap, Promoted = true, Permission = "Modify", Enabled = nameof(NotRunning), Tooltip = "Runs the entry once, now, without changing its schedule.")]
    public Task RunNow(JobQueueEntry entry, ActionContext<JobQueueEntry> context, IServiceProvider services, CancellationToken cancellationToken)
        => JobQueueActions.OneAsync(entry, context, services, (queue, id) => queue.RunNowAsync(id, cancellationToken), T("The entry will run in a moment."));

    [PageAction("Add declared parameters", Icon = Icon.ListPlus, Permission = "Modify", Enabled = nameof(NotRunning),
        Tooltip = "Adds the parameters the job declares that the entry does not have yet, empty.")]
    public void AddParameters(JobQueueEntry entry, ActionContext<JobQueueEntry> context)
    {
        var db = ExtensionExecution.Required.Db;
        var job = JobQueueService.Job(db.Metadata, entry);
        var have = context.Data.Query<JobQueueParameter>().Where(p => p.EntryId == entry.Id).Select(p => p.Name).ToList();
        var added = 0;
        foreach (var row in JobQueueService.Parameters(job, entry.Id, null).Where(r => !have.Contains(r.Name, StringComparer.OrdinalIgnoreCase)))
        {
            context.Data.Add(row);
            added++;
        }
        context.Message(added == 0 ? T("The entry already has every parameter the job declares.") : T("{0} parameter(s) added.", added));
    }

    [PageAction("Show Error", Icon = Icon.TriangleAlert, Area = ActionArea.Navigation, Enabled = nameof(HasError), Tooltip = "The last failed run, with its call stack.")]
    public void ShowError(JobQueueEntry entry, ActionContext<JobQueueEntry> context)
    {
        var line = context.Data.Query<JobQueueLogEntry>().Where(l => l.EntryId == entry.Id && l.Status == JobQueueLogStatus.Error)
            .OrderByDescending(l => l.EntryNo).FirstOrDefault()
            ?? throw new PlatformException(T("The entry has no failed run in the log."));
        context.Open(typeof(JobQueueLogEntryCard), line.SystemId);
    }

    [PageAction("Log Entries", Icon = Icon.ScrollText, Area = ActionArea.Navigation, Promoted = true, Tooltip = "Every run of the entry, newest first.")]
    public void Log(JobQueueEntry entry, ActionContext<JobQueueEntry> context) => JobQueueActions.Log(entry, context);

    public bool NotRunning(JobQueueEntry entry) => entry.Status != JobQueueStatus.InProcess;

    public bool HasError(JobQueueEntry entry) => !string.IsNullOrEmpty(entry.LastError);
}

[Page(DelayedInsert = true), Caption("Job Queue Parameters")]
public class JobQueueParametersPart : ListPartPage<JobQueueParameter>
{
    protected override void Build(ListBuilder<JobQueueParameter> list)
    {
        list.Column(p => p.Name).Width(180);
        list.Column(p => p.Value);
        list.Column(p => p.Hint);
    }
}

[Page(UsageCategory.Administration), Caption("Job Queue Log Entries")]
public class JobQueueLogEntryList : ListPage<JobQueueLogEntry>
{
    protected override void Build(ListBuilder<JobQueueLogEntry> list)
    {
        list.Column(l => l.EntryNo).Width(100);
        list.Column(l => l.Status).Control(FieldControl.Badge).Width(120);
        list.Column(l => l.Job).Width(260);
        list.Column(l => l.Description);
        list.Column(l => l.Company).Width(130);
        list.Column(l => l.StartedAt).Width(170);
        list.Column(l => l.EndedAt).Width(170);
        list.Column(l => l.Attempt).Width(90);
        list.Column(l => l.UserName).Width(140);
        list.Column(l => l.ErrorMessage).Width(300);
        list.FilterField(l => l.EntryId);
        list.OpensCard<JobQueueLogEntryCard>(l => l.EntryNo);
        list.OrderBy(l => l.EntryNo, descending: true);
        list.View("Errors", v => v.Where(l => l.Status, "Error"));
        list.Editable(_ => false);
        list.Paging(PagingMode.InfiniteScroll);
        list.RefreshWhile(l => l.Status == JobQueueLogStatus.InProcess);
    }
}

[Page, Caption("Job Queue Log Entry")]
public class JobQueueLogEntryCard : CardPage<JobQueueLogEntry>
{
    protected override void Build(CardBuilder<JobQueueLogEntry> card)
    {
        card.Group("General", g =>
        {
            g.Field(l => l.EntryNo);
            g.Field(l => l.Status).Control(FieldControl.Badge);
            g.Field(l => l.Job);
            g.Field(l => l.Description);
            g.Field(l => l.Company);
            g.Field(l => l.StartedAt);
            g.Field(l => l.EndedAt);
            g.Field(l => l.Attempt);
            g.Field(l => l.UserName);
        });
        card.Group("Error", g =>
        {
            g.Field(l => l.ErrorMessage).Control(FieldControl.Textarea).FullWidth();
            g.Field(l => l.ErrorCallStack).Control(FieldControl.Textarea).FullWidth();
        });
        card.Editable(_ => false, "Job queue log entries are written by the platform and cannot be changed.");
    }
}

[Page(UsageCategory.Administration, DelayedInsert = true), Caption("Job Queue Categories")]
public class JobQueueCategoryList : ListPage<JobQueueCategory>
{
    protected override void Build(ListBuilder<JobQueueCategory> list)
    {
        list.Column(c => c.Code).Width(160);
        list.Column(c => c.Description);
    }
}

internal static class JobQueueActions
{
    /// <summary>Runs the operation on each selected row, as <see cref="IJobQueue"/>; an error on one stops all (rolled back).</summary>
    public static async Task ForEachAsync(IQueryable<JobQueueEntry> selected, ActionContext context, IServiceProvider services, Func<IJobQueue, Guid, Task> action, Func<int, string> done)
    {
        var queue = new JobQueueService(ExtensionExecution.Required.Db, services);
        var ids = selected.Select(e => e.Id).ToList();
        foreach (var id in ids)
            await action(queue, id);
        context.Message(done(ids.Count));
    }

    public static async Task OneAsync(JobQueueEntry entry, ActionContext context, IServiceProvider services, Func<IJobQueue, Guid, Task> action, string done)
    {
        await action(new JobQueueService(ExtensionExecution.Required.Db, services), entry.Id);
        context.Message(done);
    }

    public static void Log(JobQueueEntry entry, ActionContext context)
        => context.OpenFiltered<JobQueueLogEntryList>(new Dictionary<string, string> { [nameof(JobQueueLogEntry.EntryId)] = entry.Id.ToString() });
}

/// <summary>Job queue entries in error, on the administrator's Role Center.</summary>
[Caption("Job queue entries in error")]
public class JobQueueErrorsCue : CueWidget<JobQueueEntry>
{
    protected override void Build(CueBuilder<JobQueueEntry> cue) => cue
        .Where(e => e.Status, FilterOperator.Equals, JobQueueStatus.Error)
        .Icon(Icon.CalendarX)
        .Description("Set them to ready again once fixed")
        .OpensPage<JobQueueEntryList>();
}

/// <summary>The jobs of the extensions installed in the environment, to pick one for an entry.</summary>
public sealed class JobDefinitionSource(EnvironmentAccessor session) : TableSource<JobDefinition>
{
    public override Task<IReadOnlyList<JobDefinition>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        IReadOnlyList<JobDefinition> rows =
        [
            .. session.Current.Models.Current.Jobs.OrderBy(j => j.Id, StringComparer.OrdinalIgnoreCase).Select(j => new JobDefinition
            {
                Id = j.Id,
                Caption = j.Caption,
                ExtensionId = j.Extension.Id,
                PerCompany = j.PerCompany,
                Cron = j.Cron,
                Parameters = JobQueueService.Truncate(string.Join(", ", j.Parameters.Select(p => p.Required ? p.Name + "*" : p.Name)), 500),
            }),
        ];
        return Task.FromResult(rows);
    }
}

/// <summary>The environment's job queue: entries, parameters, log and categories.</summary>
[PermissionSet("JOBQUEUE", "Job queue")]
public sealed class JobQueuePermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions
        .Table<JobQueueEntry>(TablePermission.All)
        .Table<JobQueueParameter>(TablePermission.All)
        .Table<JobQueueLogEntry>(TablePermission.Read)
        .Table<JobQueueCategory>(TablePermission.All)
        .Table<JobDefinition>(TablePermission.Read)
        .Page<JobQueueEntryList>()
        .Page<JobQueueEntryCard>()
        .Page<JobQueueParametersPart>()
        .Page<JobQueueLogEntryList>()
        .Page<JobQueueLogEntryCard>()
        .Page<JobQueueCategoryList>();
}
