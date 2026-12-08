using DotFoundry.ControlPlane;
using DotFoundry.Runtime.Environments;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace DotFoundry.Runtime.Hosting;

/// <summary>
/// On the main instance, once a minute: stops the container environments that had no requests for their idle time (not
/// production ones, unless configured otherwise) and starts those that are always on, or that have a job queue entry due
/// in the next minutes, so scheduled work runs while nobody is using the environment.
/// </summary>
public sealed class ContainerSleeper(EnvironmentRegistry registry, ContainerEnvironments state, IEnvironmentContainers containers, TimeProvider time,
    ILogger<ContainerSleeper> logger) : BackgroundService
{
    /// <summary>How far ahead a due job queue entry wakes its environment.</summary>
    public static readonly TimeSpan JobLookAhead = TimeSpan.FromMinutes(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "The container environments check failed; it runs again in a minute.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>One pass over the container environments.</summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        await registry.RefreshRemoteAsync(cancellationToken);
        var now = time.GetUtcNow();
        foreach (var environment in registry.Remote.Where(e => e.Hosting == EnvironmentHosting.Container))
        {
            try
            {
                if (state.Find(environment.Name) is null)
                    state.Observe(environment.Name, await containers.StateAsync(environment.Name, cancellationToken), containers.AddressOf(environment.Name));
                var entry = state.Find(environment.Name)!;
                if (entry.Running)
                {
                    var idleSince = now - TimeSpan.FromMinutes(state.IdleMinutes(environment));
                    if (!environment.IsAlwaysOn && entry.Requests == 0 && entry.LastActivity <= idleSince && !await HasDueJobsAsync(environment, cancellationToken))
                        await state.StopIfIdleAsync(environment.Name, idleSince, cancellationToken);
                }
                else if (environment.IsAlwaysOn || await HasDueJobsAsync(environment, cancellationToken))
                {
                    await state.EnsureStartedAsync(environment, cancellationToken);
                }
            }
            catch (Exception ex) when (ex is ContainerHostingException or TimeoutException or HttpRequestException or NpgsqlException)
            {
                logger.LogWarning(ex, "Container environment {Environment} could not be checked.", environment.Name);
            }
        }
    }

    /// <summary>Whether the environment has a ready job queue entry due within <see cref="JobLookAhead"/>.</summary>
    private async Task<bool> HasDueJobsAsync(RemoteEnvironment environment, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(registry.ConnectionStringFor(environment.DatabaseName, maxPoolSize: 2));
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "select exists(select 1 from dotfoundry.job_queue_entry where status = 0 and coalesce(next_run_at, earliest_start_at, now()) <= @until)", connection);
        command.Parameters.AddWithValue("until", (time.GetUtcNow() + JobLookAhead).UtcDateTime);
        try
        {
            return await command.ExecuteScalarAsync(cancellationToken) is true;
        }
        catch (PostgresException ex) when (ex.SqlState is "42P01" or "3F000")
        {
            return false;
        }
    }
}
