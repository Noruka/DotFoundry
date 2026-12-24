using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace DotFoundry.Data;

/// <summary>
/// The session doing the work (a browser tab, an API request, a job run) was closed by an administrator: nothing it had
/// not committed is saved. It is a cancellation, so business error handling and <c>TryRunAsync</c> let it through.
/// </summary>
public sealed class SessionClosedException(string message) : OperationCanceledException(message);

/// <summary>
/// Stops the database work of a closed session (<see cref="PlatformDbContext.SessionClosed"/>): the running command is
/// cancelled on the server, and the next command or commit throws <see cref="SessionClosedException"/>. It covers code
/// that ignores its cancellation token. Stateless: one instance serves all contexts.
/// </summary>
public sealed class ClosedSessionInterceptor : DbCommandInterceptor, IDbTransactionInterceptor
{
    public static readonly ClosedSessionInterceptor Instance = new();

    /// <summary>The session was closed while it was working.</summary>
    public const string SessionClosed = "DF0660";

    private static void Check(DbContextEventData eventData)
    {
        if (eventData.Context is PlatformDbContext { SessionClosed.IsCancellationRequested: true })
            throw new SessionClosedException($"The session was closed by an administrator. ({SessionClosed})");
    }

    private static void Watch(DbCommand command, CommandEventData eventData)
    {
        Check(eventData);
        if (eventData.Context is PlatformDbContext { SessionClosed.CanBeCanceled: true } platform)
            platform.WatchCommand(command);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    { Watch(command, eventData); return result; }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    { Watch(command, eventData); return ValueTask.FromResult(result); }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    { Watch(command, eventData); return result; }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    { Watch(command, eventData); return ValueTask.FromResult(result); }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    { Watch(command, eventData); return result; }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    { Watch(command, eventData); return ValueTask.FromResult(result); }

    public InterceptionResult TransactionCommitting(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result)
    { Check(eventData); return result; }

    public ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    { Check(eventData); return ValueTask.FromResult(result); }
}
