using DotFoundry.Runtime.Environments;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DotFoundry.Runtime.Hosting;

/// <summary>
/// In an environment's container: reads the other environments every minute, so its environment menu lists the ones
/// created, moved or deleted on the main instance.
/// </summary>
public sealed class RemoteEnvironmentsRefresher(EnvironmentRegistry registry, TimeProvider time, ILogger<RemoteEnvironmentsRefresher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await registry.RefreshRemoteAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "The list of environments could not be read again.");
            }
        }
    }
}
