namespace DotFoundry.Data;

/// <summary>
/// Waits for asynchronous work from a synchronous entry point (EF Core's synchronous <c>SaveChanges</c> and its
/// interceptors, synchronous validation). The work starts without the caller's <see cref="SynchronizationContext"/>, so its
/// continuations do not queue behind the blocked thread: on a Blazor circuit they would never run and the call would hang.
/// The execution context (and with it the current extension execution) still flows.
/// </summary>
public static class SyncOverAsync
{
    /// <summary>Runs <paramref name="work"/> and blocks until it completes, rethrowing its exception.</summary>
    public static void Run(Func<Task> work)
    {
        var previous = SynchronizationContext.Current;
        if (previous is null)
        {
            work().GetAwaiter().GetResult();
            return;
        }
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            work().GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    /// <summary>Runs <paramref name="work"/> and blocks until it returns its result, rethrowing its exception.</summary>
    public static T Run<T>(Func<Task<T>> work)
    {
        var result = default(T)!;
        // A block, not an expression: "() => result = …" returns a value, which would call this overload again.
        Run(async () => { result = await work(); });
        return result;
    }
}
