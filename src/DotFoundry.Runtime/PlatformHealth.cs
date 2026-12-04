using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime;

/// <summary>
/// Platform health for <c>/health</c>: the control plane database answers and no active environment failed to load.
/// A failing environment makes the platform "degraded" (it keeps serving the others); no database means "unhealthy".
/// It reports the status only: details go to the log and the admin center.
/// </summary>
public sealed class PlatformHealthCheck(EnvironmentRegistry registry) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = new NpgsqlConnection(registry.ControlConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand("select 1", connection);
            await command.ExecuteScalarAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or InvalidOperationException)
        {
            return HealthCheckResult.Unhealthy("The database does not answer.", ex);
        }
        return registry.FailedEnvironments.Count > 0
            ? HealthCheckResult.Degraded($"{registry.FailedEnvironments.Count} environment(s) could not be loaded.")
            : HealthCheckResult.Healthy();
    }
}
