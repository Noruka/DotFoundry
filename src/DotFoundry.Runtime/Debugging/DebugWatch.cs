using DotFoundry.Extensions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;

namespace DotFoundry.Runtime.Debugging;

/// <summary>
/// Records the extension code that the platform runs outside an <see cref="ExtensionExecution"/> when its origin belongs to
/// a debug session: the table hooks of a record saved or deleted from a page or the API (<see cref="TableService"/>) and
/// field validation that does not need data access (<see cref="EventDispatcher.ValidateAsync"/>).
/// </summary>
public sealed class DebugWatch(DebugSessions sessions, EnvironmentAccessor environment, ExecutionOrigin origin, ICurrentUser user)
{
    /// <summary>
    /// Starts recording the work that follows in the calling method, as one execution, if a debug session wants it; dispose
    /// the result when the work ends. Null when nothing is recorded or the work already belongs to an execution.
    /// </summary>
    public IDisposable? Begin()
    {
        if (!DebugProbe.Armed || ExtensionExecution.Current is not null || DebugProbe.Watching is not null)
            return null;
        return sessions.Match(environment.Current, origin, user) is { } trace ? DebugProbe.Watch(trace) : null;
    }
}
