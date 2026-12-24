using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Debugging;

/// <summary>Which executions a debug session records.</summary>
public enum DebugTarget
{
    /// <summary>The next session (browser tab) a user opens: the one who opened the debug session or another user.</summary>
    [Caption("Next session")] NextSession,

    /// <summary>A session that is already open, chosen in Active sessions.</summary>
    [Caption("Open session")] OpenSession,

    /// <summary>The next API requests of an API client or a user.</summary>
    [Caption("Next API requests")] ApiRequests,

    /// <summary>Only API requests that carry the session's <c>DotFoundry-Debug</c> header.</summary>
    [Caption("Requests with the header")] ApiHeader,

    /// <summary>The next run of a job or a job queue entry.</summary>
    [Caption("Next job run")] JobRun,
}

public enum DebugSessionStatus
{
    [Style(FieldStyle.Favorable)] Active,
    [Style(FieldStyle.Subordinate)] Closed,
    [Style(FieldStyle.Subordinate)] Expired,

    /// <summary>The process restarted while it was open: what it had recorded was lost.</summary>
    [Style(FieldStyle.Unfavorable)] Lost,
}

/// <summary>
/// A debug session of the environment: who opened it, which executions it records and until when. While it is active its
/// recording lives in memory (<see cref="DebugSessions"/>); when it closes, the snapshot is saved encrypted in
/// <see cref="DebugSnapshot"/>. The change log keeps who opened and closed each one.
/// </summary>
[Table("debug_session", DataPerCompany = false), Caption("Debug Session")]
public class DebugSession : TableEntity
{
    [MaxLength(100), Field("description"), Caption("Description")]
    public string Description { get; set; } = string.Empty;

    [Field("owner_id"), Caption("Owner Id")]
    public Guid OwnerId { get; set; }

    [MaxLength(100), Field("owner_name"), Caption("Opened by")]
    public string OwnerName { get; set; } = string.Empty;

    [Field("staff"), Caption("Platform staff")]
    public bool Staff { get; set; }

    [Field("target"), Caption("Target")]
    public DebugTarget Target { get; set; }

    [Field("target_user_id"), Caption("Target User Id")]
    public Guid? TargetUserId { get; set; }

    [MaxLength(100), Field("target_user_name"), Caption("User")]
    public string? TargetUserName { get; set; }

    [MaxLength(100), Field("target_session"), Caption("Session")]
    public string? TargetSession { get; set; }

    [MaxLength(100), Field("client_id"), Caption("API Client")]
    public string? ClientId { get; set; }

    [MaxLength(200), Field("job"), Caption("Job")]
    public string? Job { get; set; }

    /// <summary>How many requests or job runs it records (next API requests, next job run).</summary>
    [Field("requests"), Caption("Executions to Record")]
    public int Requests { get; set; }

    [MaxLength(1000), Field("points"), Caption("Snappoints")]
    public string? Points { get; set; }

    [Field("capture_sql"), Caption("Record SQL")]
    public bool CaptureSql { get; set; }

    /// <summary>A sandbox session where an attached debugger stops the recorded executions at its breakpoints.</summary>
    [Field("live"), Caption("Live")]
    public bool Live { get; set; }

    [Field("status"), Caption("Status")]
    public DebugSessionStatus Status { get; set; }

    [Field("opened_at"), Caption("Opened")]
    public DateTimeOffset OpenedAt { get; set; }

    [Field("expires_at"), Caption("Expires")]
    public DateTimeOffset ExpiresAt { get; set; }

    [Field("closed_at"), Caption("Closed")]
    public DateTimeOffset? ClosedAt { get; set; }

    [Field("executions"), Caption("Executions")]
    public int Executions { get; set; }

    [Field("events"), Caption("Recorded Lines")]
    public int Events { get; set; }

    [Field("truncated"), Caption("Truncated")]
    public bool Truncated { get; set; }

    [Field("snapshot_size"), Caption("Snapshot Size")]
    public long SnapshotSize { get; set; }

    /// <summary>When the snapshot is deleted; empty if there is none.</summary>
    [Field("snapshot_until"), Caption("Snapshot Kept Until")]
    public DateTimeOffset? SnapshotUntil { get; set; }

    /// <summary>The value of the <c>DotFoundry-Debug</c> header that sends an API request to this session.</summary>
    [Secret, MaxLength(100), Field("token"), Caption("Debug Header")]
    public string? Token { get; set; }
}

/// <summary>A closed session's snapshot: the <c>.dfsnap</c> file encrypted with Data Protection. Deleted after the retention period.</summary>
[Table("debug_snapshot", DataPerCompany = false), Caption("Debug Snapshot"), NoChangeLog]
public class DebugSnapshot : TableEntity
{
    [Field("session_id"), Caption("Debug Session")]
    public Guid SessionId { get; set; }

    [Field("content"), Caption("Content")]
    public byte[] Content { get; set; } = [];

    [Field("created_at"), Caption("Created")]
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>The environment's debugging setup: debug mode in production, what is recorded and whether platform staff may debug.</summary>
[Table("debug_setup", DataPerCompany = false), Caption("Debug Setup")]
public class DebugSetup : SetupTable
{
    /// <summary>
    /// Until when a production environment loads its packages instrumented. A sandbox always does. Set with the
    /// "Turn on debug mode" action.
    /// </summary>
    [Field("debug_mode_until"), Caption("Debug Mode Until")]
    public DateTimeOffset? DebugModeUntil { get; set; }

    /// <summary>Whether snapshots record the values of table rows; without it, only their type and key.</summary>
    [Field("capture_table_values"), Caption("Record Table Values")]
    public bool CaptureTableValues { get; set; } = true;

    /// <summary>Until when platform staff who are not members of the organization may debug here; set by the owner.</summary>
    [Field("staff_allowed_until"), Caption("Platform Staff Allowed Until")]
    public DateTimeOffset? StaffAllowedUntil { get; set; }
}

public enum ActiveSessionStatus
{
    [Style(FieldStyle.Favorable)] Active,

    /// <summary>Someone closed it and its code has not stopped yet.</summary>
    [Style(FieldStyle.Unfavorable)] Closing,
}

/// <summary>A session open in the environment right now (a browser tab, an API request, a job run): a virtual table over <see cref="SessionRegistry"/>.</summary>
[Table("active_session", Type = TableType.Virtual), Caption("Active Session")]
public class ActiveSession : TableEntity
{
    [Key, MaxLength(100), Field("session_id"), Caption("Session")]
    public string SessionId { get; set; } = string.Empty;

    [Field("kind"), Caption("Kind")]
    public ExecutionKind Kind { get; set; }

    [Field("user_id"), Caption("User Id")]
    public Guid UserId { get; set; }

    [MaxLength(100), Field("user_name"), Caption("User")]
    public string UserName { get; set; } = string.Empty;

    [MaxLength(200), Field("description"), Caption("Description")]
    public string Description { get; set; } = string.Empty;

    [MaxLength(100), Field("client_id"), Caption("API Client")]
    public string? ClientId { get; set; }

    [MaxLength(200), Field("job"), Caption("Job")]
    public string? Job { get; set; }

    [Field("job_queue_entry_id"), Caption("Job Queue Entry Id")]
    public Guid? JobQueueEntryId { get; set; }

    [MaxLength(100), Field("company"), Caption("Company")]
    public string? Company { get; set; }

    [Field("status"), Caption("Status")]
    public ActiveSessionStatus Status { get; set; }

    /// <summary>The session of whoever is looking at the list.</summary>
    [Field("own"), Caption("This Session")]
    public bool Own { get; set; }

    [Field("started_at"), Caption("Started")]
    public DateTimeOffset StartedAt { get; set; }

    [Field("debugged"), Caption("Being Debugged")]
    public bool Debugged { get; set; }
}
