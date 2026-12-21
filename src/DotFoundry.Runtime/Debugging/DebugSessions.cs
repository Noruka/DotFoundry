using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Tables;
using DotFoundry.Runtime.Environments;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Debugging;

/// <summary>What a new debug session records, already checked against the opener's permissions.</summary>
public sealed record DebugSessionPlan(
    string Description,
    Guid OwnerId,
    string OwnerName,
    bool Staff,
    DebugTarget Target,
    Guid? TargetUserId,
    string? TargetUserName,
    string? TargetSession,
    string? ClientId,
    string? Job,
    int Requests,
    string? Points,
    bool CaptureSql,
    bool CaptureTableValues,
    TimeSpan Duration,
    bool Live = false)
{
    /// <summary>
    /// The tables whose row values the opener may see in the recording: those they can read. Null: all of them. A row of
    /// any other table is recorded with its keys only, whoever's code reads it.
    /// </summary>
    public IReadOnlySet<Type>? ReadableTables { get; init; }
}

/// <summary>
/// The debug sessions open in this process and their recordings. <see cref="Extensibility.ExtensionExecution"/> asks
/// <see cref="Match"/> when an execution starts (only while <see cref="DebugProbe.Armed"/>); closing a session, by hand, on
/// expiry or once it has recorded what it was asked for, writes its snapshot encrypted in the environment's database.
/// A session lives in the memory of the process that opened it: a restart loses it (status <see cref="DebugSessionStatus.Lost"/>).
/// </summary>
public sealed class DebugSessions : IDisposable
{
    private const string Purpose = "DotFoundry.Debugging.Snapshot.v1";
    private readonly ConcurrentDictionary<Guid, ActiveDebugSession> _active = new();
    private readonly IServiceScopeFactory _scopes;
    private readonly DebuggingOptions _options;
    private readonly TimeProvider _time;
    private readonly IDataProtector _protector;
    private readonly ILogger<DebugSessions> _logger;

    public DebugSessions(IServiceScopeFactory scopes, DebuggingOptions options, TimeProvider time, IDataProtectionProvider protection, SessionRegistry registry, ILogger<DebugSessions> logger)
    {
        _scopes = scopes;
        _options = options;
        _time = time;
        _protector = protection.CreateProtector(Purpose);
        _logger = logger;
        registry.Removed += SessionEnded;
    }

    public DebuggingOptions Options => _options;

    /// <summary>Raised when a session opens or closes, so a debugged browser tab shows or hides its notice.</summary>
    public event Action? Changed;

    public IReadOnlyList<ActiveDebugSession> Of(EnvironmentRuntime environment) => [.. _active.Values.Where(s => s.Environment == environment)];

    public ActiveDebugSession? Find(Guid id) => _active.TryGetValue(id, out var session) ? session : null;

    /// <summary>Whether a session (a browser tab, a request) is being recorded by some debug session.</summary>
    public bool IsWatched(string sessionId) => _active.Values.Any(s => s.Watches(sessionId));

    /// <summary>Records the session in the environment's database and starts matching executions.</summary>
    public async Task<DebugSession> OpenAsync(EnvironmentRuntime environment, DebugSessionPlan plan, CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled)
            throw new PlatformException(T("Debugging is turned off on this instance. ({0})", DebugErrors.NotAvailable));
        if (Of(environment).Count >= _options.MaxSessionsPerEnvironment)
            throw new PlatformException(T("This environment already has {0} open debug sessions; close one first. ({1})", _options.MaxSessionsPerEnvironment, DebugErrors.TooManySessions));
        var now = _time.GetUtcNow();
        var maximum = TimeSpan.FromMinutes(Math.Max(1, _options.MaxSessionMinutes));
        var row = new DebugSession
        {
            SystemId = Guid.NewGuid(),
            Description = plan.Description,
            OwnerId = plan.OwnerId,
            OwnerName = plan.OwnerName,
            Staff = plan.Staff,
            Target = plan.Target,
            TargetUserId = plan.TargetUserId,
            TargetUserName = plan.TargetUserName,
            TargetSession = plan.TargetSession,
            ClientId = plan.ClientId,
            Job = plan.Job,
            Requests = plan.Requests,
            Points = plan.Points,
            CaptureSql = plan.CaptureSql,
            Live = plan.Live,
            Status = DebugSessionStatus.Active,
            OpenedAt = now,
            ExpiresAt = now + (plan.Duration <= TimeSpan.Zero || plan.Duration > maximum ? maximum : plan.Duration),
            Token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24)),
        };
        await using (var scope = environment.CreateScope(_scopes))
        {
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
            await MarkLostAsync(factory, environment, cancellationToken);
            await UnitOfWorkScope.RunAsync(factory, context =>
            {
                context.Add(row);
                return Task.CompletedTask;
            }, cancellationToken);
        }
        // A live session stops at the debugger's breakpoints, so it records every line.
        var capture = new DebugCapture(new DebugCaptureOptions(plan.CaptureTableValues, plan.CaptureSql, plan.Live ? [] : ParsePoints(plan.Points),
            _options.MaxEvents, _options.MaxSnapshotBytes, _options.ValueDepth, _options.ValueItems, _options.ValueTextLength)
        {
            ReadableTables = plan.ReadableTables,
        }, _time) { SessionId = row.SystemId };
        var session = new ActiveDebugSession(row, environment, capture, this);
        if (plan.Live)
            capture.Live = session.Live = new LiveDebugger(session, _options, _logger);
        _active[row.SystemId] = session;
        session.Timer = _time.CreateTimer(_ => _ = CloseQuietlyAsync(row.SystemId, DebugSessionStatus.Expired), null, row.ExpiresAt - now, Timeout.InfiniteTimeSpan);
        Rearm();
        _logger.LogInformation("Debug session {Session} opened in {Environment} by {Owner}: {Target}.", row.SystemId, environment.Name, row.OwnerName, row.Target);
        return row;
    }

    /// <summary>
    /// The trace of a new execution if it belongs to an open debug session of <paramref name="environment"/>: its session
    /// (tab, request, run) is the target, was bound to the debug session before, or carries its header.
    /// </summary>
    public DebugTrace? Match(EnvironmentRuntime environment, ExecutionOrigin? origin, ICurrentUser user)
    {
        if (origin is null || _active.IsEmpty)
            return null;
        foreach (var session in _active.Values)
        {
            if (session.Environment != environment || session.ExpiresAt <= _time.GetUtcNow())
                continue;
            switch (session.Claim(origin, user))
            {
                case ClaimResult.Yes:
                    if (user.UserId != session.Row.OwnerId && user.UserCode is { Length: > 0 } code && session.MarkTargetNotified())
                        _ = NotifyTargetAsync(session, code);
                    return session.Start(origin, user);
                case ClaimResult.ForeignHeader:
                    _logger.LogWarning("A DotFoundry-Debug header for session {Session} came from {User}, who is neither its owner nor its client; ignored. ({Code})",
                        session.Id, user.DisplayName, DebugErrors.HeaderIgnored);
                    break;
            }
        }
        return null;
    }

    /// <summary>
    /// Tells the person whose session, requests or job is recorded by someone else, once per debug session, in their
    /// notifications: what their code reads ends up in a recording they did not open.
    /// </summary>
    private async Task NotifyTargetAsync(ActiveDebugSession session, string userCode)
    {
        try
        {
            await using var scope = session.Environment.CreateScope(_scopes);
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
            await UnitOfWorkScope.RunAsync(factory, context =>
                new Notifications.NotificationService(context, scope.ServiceProvider).SendAsync(userCode,
                    T("{0} is recording your activity in a debug session until {1:t} UTC.", session.Row.OwnerName, session.ExpiresAt.UtcDateTime)),
                CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Debug session {Session}: the recorded user {User} could not be notified.", session.Id, userCode);
        }
    }

    /// <summary>Closes the session and saves its snapshot; false if it was not open in this process.</summary>
    public async Task<bool> CloseAsync(Guid id, DebugSessionStatus status = DebugSessionStatus.Closed, CancellationToken cancellationToken = default)
    {
        if (!_active.TryRemove(id, out var session))
            return false;
        session.Timer?.Dispose();
        session.Live?.Close();
        Rearm();
        var now = _time.GetUtcNow();
        var capture = session.Capture;
        var snapshot = Snapshot(session, status, now);
        var encrypted = _protector.Protect(snapshot);
        await using var scope = session.Environment.CreateScope(_scopes);
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        await UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var row = await context.Set<DebugSession>().FirstOrDefaultAsync(s => s.SystemId == id, cancellationToken);
            if (row is null) return;
            row.Status = status;
            row.ClosedAt = now;
            row.Executions = capture.Executions;
            row.Events = capture.Count;
            row.Truncated = capture.Truncated;
            row.SnapshotSize = snapshot.Length;
            row.SnapshotUntil = now.AddDays(_options.SnapshotRetentionDays);
            context.Add(new DebugSnapshot { SessionId = id, Content = encrypted, CreatedAt = now });
        }, cancellationToken);
        _logger.LogInformation("Debug session {Session} closed ({Status}): {Executions} execution(s), {Events} event(s).", id, status, capture.Executions, capture.Count);
        return true;
    }

    /// <summary>Closes every open session of the environment (or of the instance); the Admin center's emergency stop.</summary>
    public async Task<int> CloseAllAsync(EnvironmentRuntime? environment, CancellationToken cancellationToken = default)
    {
        var closed = 0;
        foreach (var session in _active.Values.Where(s => environment is null || s.Environment == environment).ToList())
            if (await CloseAsync(session.Id, DebugSessionStatus.Closed, cancellationToken)) closed++;
        return closed;
    }

    /// <summary>The decrypted <c>.dfsnap</c> of a closed session; only its owner gets it (<c>DF0436</c>).</summary>
    public async Task<(string FileName, byte[] Content)> DownloadAsync(EnvironmentRuntime environment, Guid id, Guid requester, CancellationToken cancellationToken = default)
    {
        await using var scope = environment.CreateScope(_scopes);
        await using var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken);
        var row = await context.Set<DebugSession>().AsNoTracking().FirstOrDefaultAsync(s => s.SystemId == id, cancellationToken)
            ?? throw new PlatformException(T("The debug session does not exist."));
        if (row.OwnerId != requester)
            throw new DotFoundry.Security.PermissionDeniedException(T("Only whoever opened a debug session can download its snapshot. ({0})", DebugErrors.SnapshotNotYours));
        var snapshot = await context.Set<DebugSnapshot>().AsNoTracking().Where(s => s.SessionId == id).Select(s => s.Content).FirstOrDefaultAsync(cancellationToken)
            ?? throw new PlatformException(T("This debug session has no snapshot: it is still open, was lost or its snapshot was deleted."));
        return ($"{environment.Name}-{row.OpenedAt:yyyyMMdd-HHmmss}-{id.ToString("N")[..8]}.dfsnap", _protector.Unprotect(snapshot));
    }

    /// <summary>Daily: deletes snapshots past their retention and marks sessions this process no longer has as lost.</summary>
    [Hangfire.AutomaticRetry(Attempts = 0)]
    public async Task PurgeAsync(CancellationToken cancellationToken)
    {
        await using var root = _scopes.CreateAsyncScope();
        var registry = root.ServiceProvider.GetRequiredService<EnvironmentRegistry>();
        foreach (var environment in registry.Environments.Where(e => !e.IsControlPlane))
        {
            try
            {
                await using var scope = environment.CreateScope(_scopes);
                var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
                await PurgeAsync(factory, environment, cancellationToken);
            }
            catch (Npgsql.NpgsqlException ex)
            {
                _logger.LogError(ex, "Debug snapshot cleanup of {Environment} failed.", environment.Name);
            }
        }
    }

    public const string RecurringJobId = "dotfoundry:debug-snapshots";

    internal async Task PurgeAsync(IDbContextFactory<PlatformDbContext> factory, EnvironmentRuntime environment, CancellationToken cancellationToken)
    {
        await MarkLostAsync(factory, environment, cancellationToken);
        var now = _time.GetUtcNow();
        await UnitOfWorkScope.RunAsync(factory, async context =>
        {
            if (context.Metadata.FindTable(typeof(DebugSession)) is null) return;
            var expired = await context.Set<DebugSession>().Where(s => s.SnapshotUntil != null && s.SnapshotUntil <= now).ToListAsync(cancellationToken);
            if (expired.Count == 0) return;
            var ids = expired.Select(s => s.SystemId).ToList();
            await context.Set<DebugSnapshot>().Where(s => ids.Contains(s.SessionId)).ExecuteDeleteAsync(cancellationToken);
            foreach (var session in expired)
            {
                session.SnapshotUntil = null;
                session.SnapshotSize = 0;
            }
        }, cancellationToken);
    }

    /// <summary>Rows still active that are not open in this process: the process restarted and their recording is gone.</summary>
    private async Task MarkLostAsync(IDbContextFactory<PlatformDbContext> factory, EnvironmentRuntime environment, CancellationToken cancellationToken)
    {
        var open = Of(environment).Select(s => s.Id).ToList();
        await UnitOfWorkScope.RunAsync(factory, async context =>
        {
            if (context.Metadata.FindTable(typeof(DebugSession)) is null) return;
            foreach (var row in await context.Set<DebugSession>().Where(s => s.Status == DebugSessionStatus.Active && !open.Contains(s.SystemId)).ToListAsync(cancellationToken))
            {
                row.Status = DebugSessionStatus.Lost;
                row.ClosedAt = _time.GetUtcNow();
            }
        }, cancellationToken);
    }

    internal async Task CloseQuietlyAsync(Guid id, DebugSessionStatus status)
    {
        try
        {
            await CloseAsync(id, status);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError(ex, "Debug session {Session} could not be closed.", id);
        }
    }

    private void SessionEnded(string sessionId)
    {
        foreach (var session in _active.Values.Where(s => s.Done(sessionId)).ToList())
            _ = CloseQuietlyAsync(session.Id, DebugSessionStatus.Closed);
    }

    internal void Rearm()
    {
        DebugProbe.Arm(!_active.IsEmpty);
        Changed?.Invoke();
    }

    /// <summary>"Customer.Table.cs:12, Post.cs:40" as (file, line) pairs; anything else is ignored.</summary>
    public static IReadOnlyCollection<(string File, int Line)> ParsePoints(string? points)
    {
        if (string.IsNullOrWhiteSpace(points)) return [];
        var parsed = new List<(string, int)>();
        foreach (var part in points.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = part.LastIndexOf(':');
            if (colon > 0 && int.TryParse(part[(colon + 1)..], out var line) && line > 0)
                parsed.Add((Path.GetFileName(part[..colon].Trim()), line));
        }
        return parsed;
    }

    /// <summary>
    /// The <c>.dfsnap</c> file: a zip with <c>manifest.json</c> (session, environment, the assemblies that ran with their
    /// MVID and PDB id), <c>methods.json</c> (the recorded methods and their lines) and <c>events.jsonl</c> (one event per
    /// line, in order). The format is described in docs/debugging.md.
    /// </summary>
    private byte[] Snapshot(ActiveDebugSession session, DebugSessionStatus status, DateTimeOffset closedAt)
    {
        var capture = session.Capture;
        var methods = capture.Methods.Select(ProbeRegistry.Find).OfType<ProbeMethod>().ToList();
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteJson(zip, "manifest.json", w =>
            {
                w.WriteNumber("format", 1);
                w.WriteString("platformVersion", Extensions.Gallery.PlatformSdkVersion.Current.Version.ToNormalizedString());
                w.WriteString("environment", $"{session.Environment.CustomerCode}/{session.Environment.Name}");
                w.WriteString("environmentType", session.Environment.Type.ToString());
                w.WriteStartObject("session");
                w.WriteString("id", session.Id);
                w.WriteString("description", session.Row.Description);
                w.WriteString("target", session.Row.Target.ToString());
                w.WriteString("owner", session.Row.OwnerName);
                w.WriteString("opened", session.Row.OpenedAt);
                w.WriteString("closed", closedAt);
                w.WriteString("status", status.ToString());
                w.WriteEndObject();
                w.WriteNumber("executions", capture.Executions);
                w.WriteNumber("events", capture.Count);
                w.WriteBoolean("truncated", capture.Truncated);
                w.WriteString("failure", capture.Failure);
                w.WriteStartArray("assemblies");
                foreach (var assembly in methods.Select(m => m.Assembly).Distinct())
                {
                    w.WriteStartObject();
                    w.WriteString("name", assembly.Name);
                    w.WriteString("version", assembly.Version);
                    w.WriteString("extension", assembly.ExtensionId);
                    w.WriteString("mvid", assembly.Mvid);
                    w.WriteString("pdbId", assembly.PdbId);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            });
            WriteJson(zip, "methods.json", w =>
            {
                w.WriteStartArray("methods");
                foreach (var method in methods)
                {
                    w.WriteStartObject();
                    w.WriteNumber("id", method.Id);
                    w.WriteString("assembly", method.Assembly.Name);
                    w.WriteString("type", method.Type);
                    w.WriteString("name", method.Name);
                    w.WriteStartArray("points");
                    foreach (var point in method.Points)
                    {
                        w.WriteStartObject();
                        w.WriteNumber("index", point.Index);
                        w.WriteString("document", point.Document);
                        w.WriteNumber("line", point.Line);
                        w.WriteNumber("column", point.Column);
                        w.WriteNumber("endLine", point.EndLine);
                        w.WriteNumber("endColumn", point.EndColumn);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            });
            var events = zip.CreateEntry("events.jsonl", CompressionLevel.Optimal);
            using var writer = new StreamWriter(events.Open(), new UTF8Encoding(false));
            foreach (var line in capture.Events)
                writer.WriteLine(line);
        }
        return buffer.ToArray();
    }

    private static void WriteJson(ZipArchive zip, string name, Action<Utf8JsonWriter> write)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        write(writer);
        writer.WriteEndObject();
    }

    private readonly ConcurrentDictionary<EnvironmentRuntime, ITimer> _debugModeEnds = new();

    /// <summary>
    /// Turns a production environment's debug mode on (for <see cref="DebuggingOptions.DebugModeHours"/>) or off: its
    /// packages are reloaded instrumented or not, like a reinstall. A sandbox is always instrumented.
    /// </summary>
    public async Task<DateTimeOffset?> SetDebugModeAsync(EnvironmentRuntime environment, bool on, CancellationToken cancellationToken = default)
    {
        if (on && !_options.Enabled)
            throw new PlatformException(T("Debugging is turned off on this instance. ({0})", DebugErrors.NotAvailable));
        DateTimeOffset? until = on ? _time.GetUtcNow().AddHours(Math.Max(1, _options.DebugModeHours)) : null;
        await using (var scope = environment.CreateScope(_scopes))
        {
            await UnitOfWorkScope.RunAsync(scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(), async context =>
            {
                var setup = await context.Set<DebugSetup>().FirstOrDefaultAsync(cancellationToken);
                if (setup is null)
                    context.Add(setup = new DebugSetup());
                setup.DebugModeUntil = until;
            }, cancellationToken);
        }
        if (environment.Type != EnvironmentType.Sandbox)
            await environment.Catalog.SetInstrumentedAsync(on, cancellationToken);
        ScheduleDebugModeEnd(environment, until);
        _logger.LogInformation("Debug mode of {Environment} turned {State}.", environment.Name, on ? $"on until {until:O}" : "off");
        return until;
    }

    /// <summary>Turns debug mode off when it ends, without waiting for a restart.</summary>
    internal void ScheduleDebugModeEnd(EnvironmentRuntime environment, DateTimeOffset? until)
    {
        if (_debugModeEnds.TryRemove(environment, out var previous))
            previous.Dispose();
        if (until is not { } end || environment.Type == EnvironmentType.Sandbox)
            return;
        var due = end - _time.GetUtcNow();
        _debugModeEnds[environment] = _time.CreateTimer(_ => _ = EndDebugModeAsync(environment), null, due < TimeSpan.Zero ? TimeSpan.Zero : due, Timeout.InfiniteTimeSpan);
    }

    private async Task EndDebugModeAsync(EnvironmentRuntime environment)
    {
        try
        {
            await SetDebugModeAsync(environment, false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError(ex, "Debug mode of {Environment} could not be turned off.", environment.Name);
        }
    }

    public void Dispose()
    {
        foreach (var session in _active.Values)
            session.Timer?.Dispose();
        foreach (var timer in _debugModeEnds.Values)
            timer.Dispose();
    }
}

/// <summary>When an environment's packages are instrumented (decision D1): a sandbox always, production only in debug mode.</summary>
public static class DebugMode
{
    public static async Task<bool> ShouldInstrumentAsync(EnvironmentRuntime environment, PlatformDbContext context, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (services.GetService<DebuggingOptions>() is not { Enabled: true } || environment.IsControlPlane)
            return false;
        if (environment.Type == EnvironmentType.Sandbox)
            return true;
        if (context.Metadata.FindTable(typeof(DebugSetup)) is null)
            return false;
        var until = await context.Set<DebugSetup>().AsNoTracking().Select(s => s.DebugModeUntil).FirstOrDefaultAsync(cancellationToken);
        if (until is not { } end || end <= (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow())
            return false;
        services.GetService<DebugSessions>()?.ScheduleDebugModeEnd(environment, end);
        return true;
    }
}

internal enum ClaimResult
{
    No,
    Yes,
    ForeignHeader,
}

/// <summary>An open debug session: its row, its recording and the browser tabs, requests or runs it has bound.</summary>
public sealed class ActiveDebugSession
{
    private readonly object _gate = new();
    private readonly HashSet<string> _bound = [];
    private readonly HashSet<string> _ended = [];
    private readonly DebugSessions _owner;
    private int _remaining;
    private int _running;

    internal ActiveDebugSession(DebugSession row, EnvironmentRuntime environment, DebugCapture capture, DebugSessions owner)
    {
        Row = row;
        Environment = environment;
        Capture = capture;
        _owner = owner;
        _remaining = Math.Max(1, row.Requests);
    }

    public DebugSession Row { get; }

    public Guid Id => Row.SystemId;

    public EnvironmentRuntime Environment { get; }

    public DebugCapture Capture { get; }

    public DateTimeOffset ExpiresAt => Row.ExpiresAt;

    internal ITimer? Timer { get; set; }

    private int _targetNotified;

    /// <summary>True the first time only: the recorded user is notified once per session.</summary>
    internal bool MarkTargetNotified() => Interlocked.Exchange(ref _targetNotified, 1) == 0;

    /// <summary>The live debugger of a live sandbox session; null for a recording only.</summary>
    public LiveDebugger? Live { get; internal set; }

    /// <summary>The ids of the sessions (tabs, requests, runs) it records.</summary>
    public IReadOnlyCollection<string> Bound
    {
        get { lock (_gate) return [.. _bound]; }
    }

    internal bool Watches(string sessionId)
    {
        lock (_gate)
            return _bound.Contains(sessionId) || Row.Target == DebugTarget.OpenSession && Row.TargetSession == sessionId;
    }

    internal ClaimResult Claim(ExecutionOrigin origin, ICurrentUser user)
    {
        lock (_gate)
        {
            if (_bound.Contains(origin.SessionId))
                return ClaimResult.Yes;
            if (origin.InheritedDebugSession == Id)
                return Bind(origin);
            if (origin.DebugHeader is { } header && Row.Token is { } token
                && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(header), Encoding.UTF8.GetBytes(token)))
            {
                return user.UserId == Row.OwnerId || Row.ClientId is not null && origin.ClientId == Row.ClientId
                    ? Bind(origin)
                    : ClaimResult.ForeignHeader;
            }
            switch (Row.Target)
            {
                case DebugTarget.NextSession when origin.Kind == ExecutionKind.Ui && user.UserId == Row.TargetUserId
                    && origin.StartedAt >= Row.OpenedAt && _bound.Count == 0:
                case DebugTarget.OpenSession when origin.SessionId == Row.TargetSession:
                    return Bind(origin);
                case DebugTarget.ApiRequests when origin.Kind == ExecutionKind.Api && _remaining > 0
                    && (Row.ClientId is not null ? string.Equals(origin.ClientId, Row.ClientId, StringComparison.Ordinal) : user.UserId == Row.TargetUserId):
                case DebugTarget.JobRun when origin.Kind == ExecutionKind.Job && _remaining > 0
                    && origin.Jobs.Contains(Row.Job ?? string.Empty, StringComparer.OrdinalIgnoreCase):
                    _remaining--;
                    return Bind(origin);
                default:
                    return ClaimResult.No;
            }
        }
    }

    private ClaimResult Bind(ExecutionOrigin origin)
    {
        if (_bound.Add(origin.SessionId))
            _owner.Rearm();
        return ClaimResult.Yes;
    }

    internal DebugTrace Start(ExecutionOrigin origin, ICurrentUser user)
    {
        Interlocked.Increment(ref _running);
        return Capture.Start(origin, user.DisplayName, origin.Description, () => Interlocked.Decrement(ref _running));
    }

    /// <summary>
    /// Whether the session has recorded everything it was asked for once <paramref name="sessionId"/> ends: its last request
    /// or job run, or the browser tab it was following.
    /// </summary>
    internal bool Done(string sessionId)
    {
        lock (_gate)
        {
            if (!_bound.Contains(sessionId)) return false;
            _ended.Add(sessionId);
            return Row.Target switch
            {
                DebugTarget.ApiRequests or DebugTarget.JobRun => _remaining == 0 && _bound.IsSubsetOf(_ended),
                DebugTarget.NextSession or DebugTarget.OpenSession => true,
                _ => false,
            };
        }
    }
}
