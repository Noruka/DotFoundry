using DotFoundry.Extensions;
using DotFoundry.Tables;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime.Debugging;

public enum ExecutionKind
{
    [Caption("System")] System,
    [Caption("Browser")] Ui,
    [Caption("API")] Api,
    [Caption("Job")] Job,
}

/// <summary>
/// Where the extension code of a service scope comes from: a browser session (the circuit), an API request or a job run.
/// The circuit, the API and the job runners fill it in; <see cref="Extensibility.ExtensionExecution"/> reads it to know
/// whether the execution belongs to a debug session. Scoped: one per circuit, request or run.
/// </summary>
public sealed class ExecutionOrigin(EnvironmentAccessor? session = null)
{
    public ExecutionKind Kind { get; private set; }

    /// <summary>The session's id: the circuit's for a browser tab, the request's for the API, the run's for a job.</summary>
    public string SessionId { get; private set; } = Guid.NewGuid().ToString("N");

    public DateTimeOffset StartedAt { get; private set; } = DateTimeOffset.UtcNow;

    /// <summary>The API client (client id) making the request.</summary>
    public string? ClientId { get; private set; }

    /// <summary>What started it: the page, <c>METHOD path</c> of a request, or the job; recorded as an execution's entry.</summary>
    public string? Description { get; private set; }

    /// <summary>The <c>DotFoundry-Debug</c> header of the request.</summary>
    public string? DebugHeader { get; private set; }

    /// <summary>The job id and, for a job queue entry, its id: what a "next job run" debug session names.</summary>
    public IReadOnlyList<string> Jobs { get; private set; } = [];

    /// <summary>The debug session of whoever queued the job, if it was queued while being debugged.</summary>
    public Guid? InheritedDebugSession { get; private set; }

    private readonly CancellationTokenSource _closing = new();

    /// <summary>Cancelled when an administrator closes the session: whatever it runs stops and nothing more is saved.</summary>
    public CancellationToken Closed => _closing.Token;

    /// <summary>The session as Active sessions lists it, or null before it begins.</summary>
    public SessionInfo? Info { get; private set; }

    /// <summary>The registration in <see cref="SessionRegistry"/>; disposing it removes the session from Active sessions.</summary>
    private IDisposable? _registration;

    /// <summary>A browser session: the circuit opened in <paramref name="environment"/> by <paramref name="user"/>.</summary>
    public void BeginUi(SessionRegistry registry, EnvironmentRuntime environment, ICurrentUser user, string description, TimeProvider time)
        => Begin(registry, environment, ExecutionKind.Ui, user, description, time);

    /// <summary>An API request: its trace id, the client and the debug header.</summary>
    public void BeginApi(SessionRegistry registry, EnvironmentRuntime environment, ICurrentUser user, string requestId, string? clientId, string? debugHeader, string description, TimeProvider time)
    {
        SessionId = requestId;
        ClientId = clientId;
        DebugHeader = string.IsNullOrWhiteSpace(debugHeader) ? null : debugHeader.Trim();
        Begin(registry, environment, ExecutionKind.Api, user, description, time);
    }

    /// <summary>A job run: <paramref name="jobs"/> are the job's id and the queue entry's, if any.</summary>
    public void BeginJob(SessionRegistry registry, EnvironmentRuntime environment, ICurrentUser user, IReadOnlyList<string> jobs, Guid? inherited, string description, TimeProvider time)
    {
        Jobs = jobs;
        InheritedDebugSession = inherited;
        Begin(registry, environment, ExecutionKind.Job, user, description, time);
    }

    private void Begin(SessionRegistry registry, EnvironmentRuntime environment, ExecutionKind kind, ICurrentUser user, string description, TimeProvider time)
    {
        _registration?.Dispose();
        Kind = kind;
        Description = description;
        StartedAt = time.GetUtcNow();
        Info = new SessionInfo(SessionId, kind, environment, user.UserId, user.DisplayName, description, StartedAt)
        {
            ClientId = ClientId,
            Job = Jobs.Count > 0 ? Jobs[0] : null,
            JobQueueEntryId = Jobs.Count > 1 && Guid.TryParse(Jobs[1], out var entry) ? entry : null,
            CompanySource = () => session?.CompanyName,
            Cancellation = _closing,
        };
        _registration = registry.Add(Info);
    }

    /// <summary>The session ended (the circuit closed, the request or the run finished).</summary>
    public void End()
    {
        _registration?.Dispose();
        _registration = null;
    }
}
