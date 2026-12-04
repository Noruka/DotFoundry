using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace DotFoundry.Data;

/// <summary>
/// El registro de cambios sigue a la transacción (20/11/2026): al confirmarse, lo que sus guardados dejaron pendiente va a la
/// cola (<see cref="IChangeLogSink"/>) y se escribe después en otra transacción; al revertirse, se olvida, así nunca queda
/// constancia de algo que no se guardó. Lo mismo con lo que espera a la confirmación (<see cref="PlatformDbContext.OnCommitted"/>,
/// 03/12/2026: los jobs encolados desde una acción). Sin estado propio: una instancia sirve a todos los contextos.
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

    /// <summary>Lo que esperaba a la confirmación (<see cref="PlatformDbContext.OnCommitted"/>): un fallo no deshace lo confirmado.</summary>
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
