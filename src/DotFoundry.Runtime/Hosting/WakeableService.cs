using Microsoft.Extensions.Hosting;

namespace DotFoundry.Runtime.Hosting;

/// <summary>
/// A background service that makes one pass over its pending work every <see cref="Interval"/>, or as soon as
/// <see cref="Wake"/> says there is something to do. A pass that fails is logged and the next one runs as usual: only the
/// host shutting down ends the service. A canceled operation that is not the shutdown (a request that timed out) is one more
/// failure, because letting it out would stop the whole host.
/// </summary>
public abstract class WakeableService : BackgroundService
{
    private readonly SemaphoreSlim _wake = new(0, 1);

    /// <summary>The longest wait between two passes.</summary>
    protected abstract TimeSpan Interval { get; }

    /// <summary>Logs a pass that failed.</summary>
    protected abstract void LogFailure(Exception exception);

    /// <summary>Whether the first pass runs at startup instead of after the first wait.</summary>
    protected virtual bool StartsRightAway => false;

    /// <summary>One pass over the pending work.</summary>
    protected abstract Task RunPassAsync(CancellationToken cancellationToken);

    /// <summary>Starts the next pass now instead of at the next interval.</summary>
    public void Wake()
    {
        try
        {
            if (_wake.CurrentCount == 0) _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // Someone else woke it at the same time.
        }
    }

    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (StartsRightAway) await TryPassAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _wake.WaitAsync(Interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            await TryPassAsync(stoppingToken);
        }
    }

    private async Task TryPassAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RunPassAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is shutting down.
        }
        catch (Exception ex)
        {
            LogFailure(ex);
        }
    }
}
