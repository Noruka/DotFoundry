using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Debugging;

/// <summary>
/// The environment's debug sessions. Being allowed to open this page is the permission to debug one's own sessions;
/// debugging other users' sessions, API clients or jobs also needs <see cref="ActiveSessionList"/>.
/// </summary>
[Page(UsageCategory.Administration), Caption("Debug sessions")]
public class DebugSessionList : ListPage<DebugSession>
{
    protected override void Build(ListBuilder<DebugSession> list)
    {
        list.Column(s => s.Description);
        list.Column(s => s.Status).Control(FieldControl.Badge).Width(110);
        list.Column(s => s.Target).Width(180);
        list.Column(s => s.Live).Width(80);
        list.Column(s => s.TargetUserName).Width(150);
        list.Column(s => s.ClientId).Width(150);
        list.Column(s => s.Job).Width(150);
        list.Column(s => s.OwnerName).Width(150);
        list.Column(s => s.OpenedAt).Width(170);
        list.Column(s => s.ExpiresAt).Width(170);
        list.Column(s => s.Executions).Width(110);
        list.Column(s => s.Events).Width(120);
        list.Column(s => s.SnapshotUntil).Width(170);
        list.CardPage<DebugSessionCard>();
        list.OrderBy(s => s.OpenedAt, descending: true);
        list.View("Active", v => v.Where(s => s.Status, "Active"));
        list.RefreshWhile(s => s.Status == DebugSessionStatus.Active);
    }

    [PageAction("Debug my next session", Icon = Icon.BugPlay, Promoted = true, Group = "Debug",
        Tooltip = "Records the next browser tab you open in this environment: every line of extension code it runs, with its variables.")]
    public Task NextSession(DebugNextSessionOptions options, DebugSessionService service, ActionContext<DebugSession> context)
        => DebugActions.OpenAsync(context, service.OpenNextSessionAsync(options, context.CancellationToken), service);

    [PageAction("Debug next API requests", Icon = Icon.Webhook, Group = "Debug",
        Tooltip = "Records the next API requests of an API client, or yours if you leave the client empty.")]
    public Task ApiRequests(DebugApiOptions options, DebugSessionService service, ActionContext<DebugSession> context)
        => DebugActions.OpenAsync(context, service.OpenApiAsync(options, headerOnly: false, context.CancellationToken), service);

    [PageAction("Debug requests with a header", Icon = Icon.FileCode, Group = "Debug",
        Tooltip = "Records only the API requests that carry this session's DotFoundry-Debug header, from you or from the client you name.")]
    public Task ApiHeader(DebugApiOptions options, DebugSessionService service, ActionContext<DebugSession> context)
        => DebugActions.OpenAsync(context, service.OpenApiAsync(options, headerOnly: true, context.CancellationToken), service);

    [PageAction("Debug next job run", Icon = Icon.Timer, Group = "Debug",
        Tooltip = "Records the next run of a job (its id) or of a job queue entry (its id).")]
    public Task JobRun(DebugJobOptions options, DebugSessionService service, ActionContext<DebugSession> context)
        => DebugActions.OpenAsync(context, service.OpenJobAsync(options, context.CancellationToken), service);

    [PageAction("Close", Icon = Icon.Square, Promoted = true, Enabled = nameof(IsActive),
        Tooltip = "Stops recording and saves the snapshot.")]
    public Task Close(DebugSession session, DebugSessionService service, ActionContext<DebugSession> context)
        => DebugActions.CloseAsync(session, service, context);

    [PageAction("Download snapshot", Icon = Icon.Download, Promoted = true, Enabled = nameof(HasSnapshot),
        Tooltip = "The .dfsnap file to replay in VS Code with the DotFoundry extension. Only whoever opened the session can download it.")]
    public Task Download(DebugSession session, DebugSessionService service, ActionContext<DebugSession> context)
        => DebugActions.DownloadAsync(session, service, context);

    [PageAction("Attach debugger", Icon = Icon.Plug, Enabled = nameof(IsLive),
        Tooltip = "What VS Code needs to attach to this live session and stop at its breakpoints.")]
    public void Attach(DebugSession session, DebugSessionService service, ActionContext<DebugSession> context)
        => DebugActions.Attach(session, service, context);

    [PageAction("Debug header", Icon = Icon.KeyRound, Enabled = nameof(IsActive),
        Tooltip = "The DotFoundry-Debug header that sends an API request to this session.")]
    public void Header(DebugSession session, DebugSessionService service, ActionContext<DebugSession> context)
        => DebugActions.Header(session, service, context);

    [PageAction("Active sessions", Icon = Icon.Users, Area = ActionArea.Navigation)]
    public void Sessions(ActionContext<DebugSession> context) => context.Open<ActiveSessionList>();

    [PageAction("Debug setup", Icon = Icon.Settings, Area = ActionArea.Navigation)]
    public void Setup(ActionContext<DebugSession> context) => context.Open<DebugSetupCard>();

    public bool IsActive(DebugSession session) => session.Status == DebugSessionStatus.Active;

    public bool HasSnapshot(DebugSession session) => session.SnapshotUntil is not null;

    public bool IsLive(DebugSession session) => session.Live && session.Status == DebugSessionStatus.Active;
}

[Page, Caption("Debug session")]
public class DebugSessionCard : CardPage<DebugSession>
{
    protected override void Build(CardBuilder<DebugSession> card)
    {
        card.Group("General", g =>
        {
            g.Field(s => s.Description);
            g.Field(s => s.Status).Control(FieldControl.Badge);
            g.Field(s => s.Target);
            g.Field(s => s.TargetUserName);
            g.Field(s => s.TargetSession);
            g.Field(s => s.ClientId);
            g.Field(s => s.Job);
            g.Field(s => s.Requests);
            g.Field(s => s.Points);
            g.Field(s => s.CaptureSql);
            g.Field(s => s.Live);
        });
        card.Group("Recording", g =>
        {
            g.Field(s => s.OwnerName);
            g.Field(s => s.Staff);
            g.Field(s => s.OpenedAt);
            g.Field(s => s.ExpiresAt);
            g.Field(s => s.ClosedAt);
            g.Field(s => s.Executions);
            g.Field(s => s.Events);
            g.Field(s => s.Truncated);
            g.Field(s => s.SnapshotSize);
            g.Field(s => s.SnapshotUntil);
        });
    }

    [PageAction("Close", Icon = Icon.Square, Promoted = true, Enabled = nameof(IsActive), Tooltip = "Stops recording and saves the snapshot.")]
    public Task Close(DebugSession session, DebugSessionService service, ActionContext<DebugSession> context)
        => DebugActions.CloseAsync(session, service, context);

    [PageAction("Download snapshot", Icon = Icon.Download, Promoted = true, Enabled = nameof(HasSnapshot),
        Tooltip = "The .dfsnap file to replay in VS Code with the DotFoundry extension. Only whoever opened the session can download it.")]
    public Task Download(DebugSession session, DebugSessionService service, ActionContext<DebugSession> context)
        => DebugActions.DownloadAsync(session, service, context);

    [PageAction("Attach debugger", Icon = Icon.Plug, Enabled = nameof(IsLive),
        Tooltip = "What VS Code needs to attach to this live session and stop at its breakpoints.")]
    public void Attach(DebugSession session, DebugSessionService service, ActionContext<DebugSession> context)
        => DebugActions.Attach(session, service, context);

    [PageAction("Debug header", Icon = Icon.KeyRound, Enabled = nameof(IsActive), Tooltip = "The DotFoundry-Debug header that sends an API request to this session.")]
    public void Header(DebugSession session, DebugSessionService service, ActionContext<DebugSession> context)
        => DebugActions.Header(session, service, context);

    public bool IsActive(DebugSession session) => session.Status == DebugSessionStatus.Active;

    public bool HasSnapshot(DebugSession session) => session.SnapshotUntil is not null;

    public bool IsLive(DebugSession session) => session.Live && session.Status == DebugSessionStatus.Active;
}

/// <summary>
/// The sessions open in the environment right now, to see who is doing what, close them or choose one to debug. Being
/// allowed to open this page is part of the permission to debug other users' sessions; closing needs Delete on
/// <see cref="ActiveSession"/>.
/// </summary>
[Page(UsageCategory.Administration), Caption("Active sessions")]
public class ActiveSessionList : ListPage<ActiveSession>
{
    protected override void Build(ListBuilder<ActiveSession> list)
    {
        list.Column(s => s.UserName).Width(180);
        list.Column(s => s.Kind).Width(130);
        list.Column(s => s.Status).Control(FieldControl.Badge).Width(130);
        list.Column(s => s.Description);
        list.Column(s => s.StartedAt).Width(180);
        list.Column(s => s.Own).Width(160);
        list.Column(s => s.ClientId).Width(170);
        list.Column(s => s.Job).Width(180);
        list.Column(s => s.Company).Width(150);
        list.Column(s => s.Debugged).Width(190);
        list.OrderBy(s => s.StartedAt);
        list.View("Browser tabs", v => v.Where(s => s.Kind, "Ui"));
        list.View("API calls", v => v.Where(s => s.Kind, "Api"));
        list.View("Job runs", v => v.Where(s => s.Kind, "Job"));
        list.RefreshWhile(s => s.Kind != ExecutionKind.Ui || s.Status == ActiveSessionStatus.Closing);
    }

    [PageAction("Close session", Icon = Icon.CircleX, Promoted = true, Permission = "Delete",
        Confirm = "What the selected sessions are doing is cancelled and what they have not saved is lost. Their users are not signed out.",
        Tooltip = "Cancels the selected browser tabs, API calls or job runs.")]
    public void CloseSession(IQueryable<ActiveSession> selected, SessionControl control, ActionContext<ActiveSession> context)
        => Closed(context, control.Close([.. selected.Select(s => s.SessionId)]));

    [PageAction("Close all sessions of this user", Icon = Icon.UserX, Promoted = true, Permission = "Delete", Enabled = nameof(HasUser),
        Confirm = "Everything this user or API client has open in this environment is cancelled, except the session you are using. They are not blocked and can come back in.",
        Tooltip = "Closes the tabs, API calls and job runs this user or API client has open in this environment.")]
    public void CloseUser(ActiveSession session, SessionControl control, ActionContext<ActiveSession> context)
        => Closed(context, control.CloseAllOf(session.UserId));

    private static void Closed(ActionContext context, int count)
        => context.Message(count == 0 ? T("There was no open session left to close.") : T("{0} session(s) closed.", count));

    public bool HasUser(ActiveSession session) => session.UserId != Guid.Empty;

    [PageAction("Job queue entry", Icon = Icon.ListChecks, Area = ActionArea.Navigation, Enabled = nameof(HasEntry), Tooltip = "The job queue entry this run comes from.")]
    public async Task JobQueueEntry(ActiveSession session, ActionContext<ActiveSession> context)
    {
        var entry = await context.Data.Query<JobQueue.JobQueueEntry>().FirstOrDefaultAsync(e => e.Id == session.JobQueueEntryId, context.CancellationToken)
            ?? throw new PlatformException(T("The job queue entry no longer exists."));
        context.Open<JobQueue.JobQueueEntryCard>(entry);
    }

    public bool HasEntry(ActiveSession session) => session.JobQueueEntryId is not null;

    [PageAction("Debug this session", Icon = Icon.BugPlay, Promoted = true,
        Tooltip = "Records what this browser tab runs from its next action on.")]
    public Task DebugSession(ActiveSession session, DebugNextSessionOptions options, DebugSessionService service, ActionContext<ActiveSession> context)
        => DebugActions.OpenAsync(context, service.OpenOpenSessionAsync(session.SessionId, options, context.CancellationToken), service);

    [PageAction("Debug this user's next session", Icon = Icon.UserSearch, Promoted = true,
        Tooltip = "Records the next browser tab this user opens in this environment.")]
    public Task DebugUser(ActiveSession session, DebugNextSessionOptions options, DebugSessionService service, ActionContext<ActiveSession> context)
        => DebugActions.OpenAsync(context, service.OpenNextSessionAsync(options, context.CancellationToken, session.UserId, session.UserName), service);

    [PageAction("Debug sessions", Icon = Icon.Bug, Area = ActionArea.Navigation)]
    public void Sessions(ActionContext<ActiveSession> context) => context.Open<DebugSessionList>();
}

[Page(UsageCategory.Administration), Caption("Debug Setup")]
public class DebugSetupCard : SetupPage<DebugSetup>
{
    protected override void Build(CardBuilder<DebugSetup> card)
    {
        card.Group("General", g =>
        {
            g.Field(s => s.DebugModeUntil).ReadOnly()
                .Help("A production environment only records extension code while it is in debug mode; turning it on reloads its extensions, like a reinstall. A sandbox is always ready.");
            g.Field(s => s.CaptureTableValues).Help("Without it, snapshots only record the type and key of table rows, not their values.");
            g.Field(s => s.StaffAllowedUntil).ReadOnly()
                .Help("Platform staff who are not members of this organization can only debug here until this date, after the owner allows it.");
        });
    }

    [PageAction("Turn on debug mode", Icon = Icon.BugPlay, Promoted = true,
        Confirm = "The extensions of this environment are reloaded so they can be debugged; open pages ask to reload. Debug mode turns itself off after a while.")]
    public Task DebugModeOn(DebugSessionService service, ActionContext<DebugSetup> context) => DebugActions.DebugModeAsync(service, context, on: true);

    [PageAction("Turn off debug mode", Icon = Icon.BugOff, Confirm = "The extensions of this environment are reloaded without debugging; open pages ask to reload.")]
    public Task DebugModeOff(DebugSessionService service, ActionContext<DebugSetup> context) => DebugActions.DebugModeAsync(service, context, on: false);

    [PageAction("Allow platform staff for 24 hours", Icon = Icon.ShieldCheck, Group = "Staff",
        Tooltip = "Lets platform staff who are not members of this organization open debug sessions here for the next 24 hours.")]
    public Task AllowStaff(DebugSessionService service, ActionContext<DebugSetup> context) => DebugActions.StaffAsync(service, context, allow: true);

    [PageAction("Withdraw platform staff", Icon = Icon.ShieldOff, Group = "Staff")]
    public Task WithdrawStaff(DebugSessionService service, ActionContext<DebugSetup> context) => DebugActions.StaffAsync(service, context, allow: false);

    [PageAction("Debug sessions", Icon = Icon.Bug, Area = ActionArea.Navigation)]
    public void Sessions(ActionContext<DebugSetup> context) => context.Open<DebugSessionList>();
}

/// <summary>What "Debug my next session" and "Debug this session" ask for.</summary>
[Table("debug_next_session_options", Type = TableType.Virtual), Caption("Debug Session Options")]
public class DebugNextSessionOptions : TableEntity
{
    [MaxLength(100), Field("description"), Caption("Description")]
    public string Description { get; set; } = string.Empty;

    [MaxLength(1000), Field("points"), Caption("Snappoints")]
    public string? Points { get; set; }

    [Field("capture_sql"), Caption("Record SQL")]
    public bool CaptureSql { get; set; }

    /// <summary>In a sandbox, an attached debugger (VS Code) stops these executions at its breakpoints.</summary>
    [Field("live"), Caption("Live (sandbox)")]
    public bool Live { get; set; }

    [MinValue(1), MaxValue(30)]
    [Field("minutes"), Caption("Minutes")]
    public int Minutes { get; set; } = 30;
}

/// <summary>What the API debug actions ask for.</summary>
[Table("debug_api_options", Type = TableType.Virtual), Caption("Debug API Options")]
public class DebugApiOptions : TableEntity
{
    [MaxLength(100), Field("description"), Caption("Description")]
    public string Description { get; set; } = string.Empty;

    [MaxLength(100), Field("client_id"), Caption("API Client")]
    public string? ClientId { get; set; }

    [MinValue(1), MaxValue(100)]
    [Field("requests"), Caption("Requests to Record")]
    public int Requests { get; set; } = 1;

    [MaxLength(1000), Field("points"), Caption("Snappoints")]
    public string? Points { get; set; }

    [Field("capture_sql"), Caption("Record SQL")]
    public bool CaptureSql { get; set; }

    /// <summary>In a sandbox, an attached debugger (VS Code) stops these executions at its breakpoints.</summary>
    [Field("live"), Caption("Live (sandbox)")]
    public bool Live { get; set; }

    [MinValue(1), MaxValue(30)]
    [Field("minutes"), Caption("Minutes")]
    public int Minutes { get; set; } = 30;
}

/// <summary>What "Debug next job run" asks for.</summary>
[Table("debug_job_options", Type = TableType.Virtual), Caption("Debug Job Options")]
public class DebugJobOptions : TableEntity
{
    [MaxLength(100), Field("description"), Caption("Description")]
    public string Description { get; set; } = string.Empty;

    [MaxLength(200), Field("job"), Caption("Job")]
    public string Job { get; set; } = string.Empty;

    [MinValue(1), MaxValue(100)]
    [Field("requests"), Caption("Runs to Record")]
    public int Requests { get; set; } = 1;

    [MaxLength(1000), Field("points"), Caption("Snappoints")]
    public string? Points { get; set; }

    [Field("capture_sql"), Caption("Record SQL")]
    public bool CaptureSql { get; set; }

    /// <summary>In a sandbox, an attached debugger (VS Code) stops these executions at its breakpoints.</summary>
    [Field("live"), Caption("Live (sandbox)")]
    public bool Live { get; set; }

    [MinValue(1), MaxValue(30)]
    [Field("minutes"), Caption("Minutes")]
    public int Minutes { get; set; } = 30;
}

internal static class DebugActions
{
    public static async Task OpenAsync(ActionContext context, Task<DebugSession> opening, DebugSessionService service)
    {
        var session = await opening;
        if (session.Live)
        {
            Attach(session, service, context);
            return;
        }
        context.Message(session.Target == DebugTarget.ApiHeader
            ? T("Debug session open until {0}. Send API requests with the header {1}: {2}", service.Format(session.ExpiresAt), DebugSessionService.HeaderName, session.Token!)
            : T("Debug session open until {0}. Close it to save the snapshot, or it closes itself when it has recorded what you asked for.", service.Format(session.ExpiresAt)));
    }

    public static async Task CloseAsync(DebugSession session, DebugSessionService service, ActionContext context)
    {
        await service.CloseAsync(session, context.CancellationToken);
        context.Message(T("Debug session closed; its snapshot can be downloaded."));
    }

    public static async Task DownloadAsync(DebugSession session, DebugSessionService service, ActionContext context)
    {
        var (name, content) = await service.DownloadAsync(session, context.CancellationToken);
        context.Download(name, "application/zip", content);
    }

    public static void Attach(DebugSession session, DebugSessionService service, ActionContext context)
    {
        var (environment, token) = service.Attach(session);
        context.Message(T("Live debug session open until {0}. In VS Code, attach to environment {1} with session {2} and token {3}.",
            service.Format(session.ExpiresAt), environment, session.SystemId, token));
    }

    public static void Header(DebugSession session, DebugSessionService service, ActionContext context)
        => context.Message(T("Send API requests with the header {0}: {1}", DebugSessionService.HeaderName, service.Header(session)));

    public static async Task DebugModeAsync(DebugSessionService service, ActionContext context, bool on)
    {
        var until = await service.SetDebugModeAsync(on, context.CancellationToken);
        context.Message(until is { } end ? T("Debug mode is on until {0}.", service.Format(end)) : T("Debug mode is off."));
    }

    public static async Task StaffAsync(DebugSessionService service, ActionContext context, bool allow)
    {
        var until = await service.AllowStaffAsync(allow, context.CancellationToken);
        context.Message(until is { } end ? T("Platform staff can debug this environment until {0}.", service.Format(end)) : T("Platform staff can no longer debug this environment."));
    }
}

/// <summary>Debug session rows are written only by <see cref="DebugSessions"/>.</summary>
public sealed class DebugSessionSource : TableSource<DebugSession>
{
    public override TableOperations Operations => TableOperations.Read;
}

public sealed class ActiveSessionSource(SessionRegistry registry, DebugSessions sessions, Environments.EnvironmentAccessor environment, ExecutionOrigin origin) : TableSource<ActiveSession>
{
    public override TableOperations Operations => TableOperations.Read;

    public override Task<IReadOnlyList<ActiveSession>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ActiveSession>>([.. registry.Of(environment.Current).Select(s => new ActiveSession
        {
            SessionId = s.SessionId,
            Kind = s.Kind,
            UserId = s.UserId,
            UserName = s.UserName,
            Description = s.Description,
            ClientId = s.ClientId,
            Job = s.Job,
            JobQueueEntryId = s.JobQueueEntryId,
            Company = s.Company,
            Status = s.ClosedBy is null ? ActiveSessionStatus.Active : ActiveSessionStatus.Closing,
            Own = s.SessionId == origin.SessionId,
            StartedAt = s.StartedAt,
            Debugged = sessions.IsWatched(s.SessionId),
        })]);
}

/// <summary>See the environment's active sessions and close them.</summary>
[PermissionSet("SESSIONS", "Active sessions")]
public sealed class ActiveSessionPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions
        .Table<ActiveSession>(TablePermission.Read | TablePermission.Delete)
        .Page<ActiveSessionList>();
}
