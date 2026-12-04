using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime;

/// <summary>
/// La salud de la plataforma para <c>/health</c> (03/12/2026, hallazgo 20 del informe de solidez): la base de datos del
/// plano de control responde y no hay entornos activos que fallaran al cargar. Un entorno que falla deja la plataforma
/// «degradada» (sigue sirviendo a los demás); sin base de datos, «no sana». Solo da el estado: el detalle va al registro y
/// al centro de administración.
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
