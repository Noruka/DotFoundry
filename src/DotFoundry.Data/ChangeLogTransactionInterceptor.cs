using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace DotFoundry.Data;

/// <summary>
/// The change log follows the transaction: on commit, what its saves left pending goes to the
/// queue (<see cref="IChangeLogSink"/>) and is written later in another transaction; on rollback it is discarded, so
/// nothing is ever logged that was not saved. The same applies to callbacks waiting for the commit
/// (<see cref="PlatformDbContext.OnCommitted"/>, such as jobs enqueued from an action). Stateless: one instance serves all contexts.
/// </summary>
public sealed class ChangeLogTransactionInterceptor : DbTransactionInterceptor
{
    public static readonly ChangeLogTransactionInterceptor Instance = new();

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData)
    {
        if (eventData.Context is PlatformDbContext platform)
        {
            ChangeLogCapture.FlushAsync(platform, CancellationToken.None).AsTask().GetAwaiter().GetResult();
            RunAfterCommit(platform);
        }
    }

    public override async Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is PlatformDbContext platform)
        {
            await ChangeLogCapture.FlushAsync(platform, cancellationToken);
            RunAfterCommit(platform);
        }
    }

    /// <summary>Runs the callbacks waiting for the commit (<see cref="PlatformDbContext.OnCommitted"/>): a failure does not undo the commit.</summary>
    private static void RunAfterCommit(PlatformDbContext platform)
    {
        foreach (var action in platform.TakeAfterCommit() ?? [])
            action();
    }

    public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData)
    {
        if (eventData.Context is PlatformDbContext platform) { ChangeLogCapture.Discard(platform, pending: true); platform.TakeAfterCommit(); }
    }

    public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is PlatformDbContext platform) { ChangeLogCapture.Discard(platform, pending: true); platform.TakeAfterCommit(); }
        return Task.CompletedTask;
    }

    public override void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData)
    {
        if (eventData.Context is PlatformDbContext platform) { ChangeLogCapture.Discard(platform, pending: true); platform.TakeAfterCommit(); }
    }

    public override Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is PlatformDbContext platform) { ChangeLogCapture.Discard(platform, pending: true); platform.TakeAfterCommit(); }
        return Task.CompletedTask;
    }
}
