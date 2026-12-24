using System.Collections.Concurrent;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime.Debugging;

/// <summary>A session of <see cref="SessionRegistry"/>.</summary>
public sealed class SessionInfo(string sessionId, ExecutionKind kind, EnvironmentRuntime environment, Guid userId, string userName, string description, DateTimeOffset startedAt)
{
    public string SessionId { get; } = sessionId;
    public ExecutionKind Kind { get; } = kind;
    public EnvironmentRuntime Environment { get; } = environment;

    /// <summary>Who the session acts as; empty for a job that runs as the system.</summary>
    public Guid UserId { get; } = userId;

    public string UserName { get; } = userName;

    /// <summary>What it is doing: the page a browser tab shows, <c>METHOD path</c> of a request, the job's description.</summary>
    public string Description { get; set; } = description;

    public DateTimeOffset StartedAt { get; } = startedAt;

    /// <summary>The API client (client id) of a request.</summary>
    public string? ClientId { get; init; }

    /// <summary>The id of the job a run executes.</summary>
    public string? Job { get; init; }

    /// <summary>The job queue entry of a run.</summary>
    public Guid? JobQueueEntryId { get; init; }

    /// <summary>The session's company at each moment: a request only knows it once its address is read.</summary>
    internal Func<string?>? CompanySource { get; init; }

    public string? Company => CompanySource?.Invoke();

    /// <summary>Who closed the session; null while it is open. A closed session stays listed until its work stops.</summary>
    public string? ClosedBy { get; private set; }

    internal CancellationTokenSource? Cancellation { get; init; }

    private readonly Lock _gate = new();

    /// <summary>Cancels the session's work; false if someone had already closed it.</summary>
    internal bool Close(string closedBy)
    {
        lock (_gate)
        {
            if (Cancellation is null || ClosedBy is not null) return false;
            ClosedBy = closedBy;
        }
        // The token is cancelled at once; its callbacks (extension code among them) do not run on, nor fail, the closer's thread.
        _ = Cancellation.CancelAsync().ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        return true;
    }
}

/// <summary>
/// The sessions open in this process (browser tabs, API requests, job runs), for the Active sessions page, where they are
/// identified, closed or chosen to debug. In memory: each host process lists its own.
/// </summary>
public sealed class SessionRegistry
{
    private readonly ConcurrentDictionary<string, SessionInfo> _sessions = new();

    /// <summary>Raised with the id of a session that ended.</summary>
    public event Action<string>? Removed;

    public IDisposable Add(SessionInfo session)
    {
        _sessions[session.SessionId] = session;
        return new Registration(this, session.SessionId);
    }

    public IReadOnlyList<SessionInfo> Of(EnvironmentRuntime environment)
        => [.. _sessions.Values.Where(s => s.Environment == environment).OrderBy(s => s.StartedAt)];

    public SessionInfo? Find(string sessionId) => _sessions.TryGetValue(sessionId, out var session) ? session : null;

    private sealed class Registration(SessionRegistry registry, string sessionId) : IDisposable
    {
        public void Dispose()
        {
            if (registry._sessions.TryRemove(sessionId, out _))
                registry.Removed?.Invoke(sessionId);
        }
    }
}
