using Microsoft.EntityFrameworkCore;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Tables;
using DotFoundry.Runtime.Environments;
using DotFoundry.Security;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Debugging;

/// <summary>
/// The debug pages' operations for the acting user, with the rules of who may debug what:
/// opening <see cref="DebugSessionList"/> lets someone debug their own sessions; another user's session, an API client or
/// a job also needs <see cref="ActiveSessionList"/>; platform staff who are not members of the organization need the
/// owner's consent (<see cref="DebugSetup.StaffAllowedUntil"/>); a production environment must be in debug mode.
/// </summary>
public sealed class DebugSessionService(EnvironmentAccessor environment, ICurrentUser user, IPermissions permissions, DebugSessions sessions,
    SessionRegistry registry, IDbContextFactory<PlatformDbContext> factory, TimeProvider time, UserTimeZone? zone = null, IEnvironmentMembership? membership = null)
{
    /// <summary>The header that sends an API request to a debug session.</summary>
    public const string HeaderName = "DotFoundry-Debug";

    public Task<DebugSession> OpenNextSessionAsync(DebugNextSessionOptions options, CancellationToken cancellationToken, Guid? userId = null, string? userName = null)
    {
        var other = userId is { } id && id != user.UserId;
        return OpenAsync(other, options.Minutes, setup => Plan(setup, options.Description, DebugTarget.NextSession, options.Points, options.CaptureSql, options.Minutes, options.Live) with
        {
            TargetUserId = userId ?? user.UserId,
            TargetUserName = userName ?? user.DisplayName,
        }, cancellationToken);
    }

    public Task<DebugSession> OpenOpenSessionAsync(string sessionId, DebugNextSessionOptions options, CancellationToken cancellationToken)
    {
        var target = registry.Find(sessionId);
        if (target is null || target.Environment != environment.Current)
            throw new PlatformException(T("That session is no longer open."));
        return OpenAsync(target.UserId != user.UserId, options.Minutes, setup => Plan(setup, options.Description, DebugTarget.OpenSession, options.Points, options.CaptureSql, options.Minutes, options.Live) with
        {
            TargetUserId = target.UserId,
            TargetUserName = target.UserName,
            TargetSession = target.SessionId,
        }, cancellationToken);
    }

    public Task<DebugSession> OpenApiAsync(DebugApiOptions options, bool headerOnly, CancellationToken cancellationToken)
    {
        var client = string.IsNullOrWhiteSpace(options.ClientId) ? null : options.ClientId.Trim();
        return OpenAsync(client is not null, options.Minutes, setup => Plan(setup, options.Description, headerOnly ? DebugTarget.ApiHeader : DebugTarget.ApiRequests, options.Points, options.CaptureSql, options.Minutes, options.Live) with
        {
            ClientId = client,
            TargetUserId = client is null ? user.UserId : null,
            TargetUserName = client is null ? user.DisplayName : null,
            Requests = options.Requests,
        }, cancellationToken);
    }

    public Task<DebugSession> OpenJobAsync(DebugJobOptions options, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Job))
            throw new PlatformException(T("Give the id of the job or of the job queue entry."));
        return OpenAsync(true, options.Minutes, setup => Plan(setup, options.Description, DebugTarget.JobRun, options.Points, options.CaptureSql, options.Minutes, options.Live) with
        {
            Job = options.Job.Trim(),
            Requests = options.Requests,
        }, cancellationToken);
    }

    public async Task CloseAsync(DebugSession session, CancellationToken cancellationToken)
    {
        if (session.OwnerId != user.UserId)
            RequireOthers();
        if (!await sessions.CloseAsync(session.SystemId, DebugSessionStatus.Closed, cancellationToken))
            throw new PlatformException(T("This debug session is not open in this process. ({0})", DebugErrors.NotAvailable));
    }

    public async Task<(string FileName, byte[] Content)> DownloadAsync(DebugSession session, CancellationToken cancellationToken)
    {
        RequireOwn();
        return await sessions.DownloadAsync(environment.Current, session.SystemId, user.UserId, cancellationToken);
    }

    /// <summary>The session's header value; only for its owner.</summary>
    public string Header(DebugSession session)
    {
        if (session.OwnerId != user.UserId)
            throw new PermissionDeniedException(T("Only whoever opened a debug session sees its header. ({0})", DebugErrors.NotAllowed));
        return sessions.Find(session.SystemId)?.Row.Token ?? throw new PlatformException(T("This debug session is not open in this process. ({0})", DebugErrors.NotAvailable));
    }

    /// <summary>What a debugger needs to attach to a live session: the environment (<c>tenant/environment</c>) and the token; only for its owner.</summary>
    public (string Environment, string Token) Attach(DebugSession session)
    {
        if (!session.Live)
            throw new PlatformException(T("This debug session is not live: open one with Live to attach a debugger. ({0})", LiveDebugErrors.AttachRejected));
        var current = environment.Current;
        return ($"{current.CustomerCode}/{current.Name}", Header(session));
    }

    public async Task<DateTimeOffset?> SetDebugModeAsync(bool on, CancellationToken cancellationToken)
    {
        RequireOwn();
        permissions.Require(typeof(DebugSetup), TablePermission.Modify);
        await RequireStaffConsentAsync(cancellationToken);
        if (environment.Current.Type == EnvironmentType.Sandbox)
            throw new PlatformException(T("A sandbox is always ready to debug; debug mode is only for production environments."));
        return await sessions.SetDebugModeAsync(environment.Current, on, cancellationToken);
    }

    /// <summary>The owner's consent for platform staff (decision D5): staff cannot give it to themselves.</summary>
    public async Task<DateTimeOffset?> AllowStaffAsync(bool allow, CancellationToken cancellationToken)
    {
        permissions.Require(typeof(DebugSetup), TablePermission.Modify);
        if (IsStaffGuest)
            throw new PermissionDeniedException(T("Only the organization decides whether platform staff can debug its environments. ({0})", DebugErrors.NotAllowed));
        DateTimeOffset? until = allow ? time.GetUtcNow().AddHours(24) : null;
        await UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var setup = await context.Set<DebugSetup>().FirstOrDefaultAsync(cancellationToken);
            if (setup is null)
                context.Add(setup = new DebugSetup());
            setup.StaffAllowedUntil = until;
        }, cancellationToken);
        return until;
    }

    /// <summary>A time in the user's time zone, for messages.</summary>
    public string Format(DateTimeOffset value)
    {
        var local = zone is null ? value : TimeZoneInfo.ConvertTime(value, zone.Current);
        return local.ToString("g", System.Globalization.CultureInfo.CurrentCulture);
    }

    private bool IsStaffGuest => membership?.IsStaffGuest(user.Principal, environment.Current) == true;

    private async Task<DebugSession> OpenAsync(bool others, int minutes, Func<DebugSetup, DebugSessionPlan> plan, CancellationToken cancellationToken)
    {
        RequireOwn();
        if (others)
            RequireOthers();
        var setup = await SetupAsync(cancellationToken);
        if (IsStaffGuest && !(setup.StaffAllowedUntil > time.GetUtcNow()))
            throw new PermissionDeniedException(T("Platform staff can only debug this environment after its organization allows it in Debug Setup. ({0})", DebugErrors.NotAllowed));
        var current = environment.Current;
        // The recording shows rows read by someone else's code: only the tables the opener can read keep their values.
        var planned = plan(setup) with
        {
            ReadableTables = permissions.IsSuper ? null : current.Models.Current.Tables
                .Where(t => !t.IsExtension && permissions.Can(t.ClrType, TablePermission.Read)).Select(t => t.ClrType).ToHashSet(),
        };
        if (planned.Live && current.Type != EnvironmentType.Sandbox)
            throw new PlatformException(T("Live debugging stops the code that runs, so it is only available in sandbox environments. ({0})", LiveDebugErrors.NotSandbox));
        if (current.Type != EnvironmentType.Sandbox && !current.Catalog.Instrumented)
            throw new PlatformException(T("This production environment is not in debug mode: turn it on in Debug Setup first. ({0})", DebugErrors.DebugModeOff));
        return await sessions.OpenAsync(current, planned, cancellationToken);
    }

    private DebugSessionPlan Plan(DebugSetup setup, string description, DebugTarget target, string? points, bool captureSql, int minutes, bool live) => new(
        string.IsNullOrWhiteSpace(description) ? T(target switch
        {
            DebugTarget.NextSession => "Next session",
            DebugTarget.OpenSession => "Open session",
            DebugTarget.ApiRequests => "Next API requests",
            DebugTarget.ApiHeader => "Requests with the header",
            _ => "Next job run",
        }) : description.Trim(),
        user.UserId, user.DisplayName, IsStaffGuest, target, null, null, null, null, null, 1, points, captureSql, setup.CaptureTableValues,
        TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 30)), live);

    private async Task<DebugSetup> SetupAsync(CancellationToken cancellationToken)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        return await context.Set<DebugSetup>().AsNoTracking().FirstOrDefaultAsync(cancellationToken) ?? new DebugSetup();
    }

    private async Task RequireStaffConsentAsync(CancellationToken cancellationToken)
    {
        if (IsStaffGuest && !((await SetupAsync(cancellationToken)).StaffAllowedUntil > time.GetUtcNow()))
            throw new PermissionDeniedException(T("Platform staff can only debug this environment after its organization allows it in Debug Setup. ({0})", DebugErrors.NotAllowed));
    }

    private void RequireOwn()
    {
        if (!permissions.CanRun(typeof(DebugSessionList)))
            throw new PermissionDeniedException(T("You cannot debug in this environment: you need permission to open Debug sessions. ({0})", DebugErrors.NotAllowed));
    }

    /// <summary>
    /// Debugging someone else records what their code reads: it takes opening Active sessions and changing Debug Setup,
    /// which a role gets on purpose, not with a broad read-only set.
    /// </summary>
    private void RequireOthers()
    {
        if (!permissions.CanRun(typeof(ActiveSessionList)) || !permissions.Can(typeof(DebugSetup), TablePermission.Modify))
            throw new PermissionDeniedException(T("Debugging other users' sessions, API clients or jobs needs permission to open Active sessions and to modify Debug Setup. ({0})", DebugErrors.NotAllowed));
    }
}
