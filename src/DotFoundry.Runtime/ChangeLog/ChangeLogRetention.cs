using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime.ChangeLog;

/// <summary>
/// La retención del registro de cambios (20/11/2026): cada noche, en todos los entornos, borra las entradas más antiguas que
/// los días de <see cref="ChangeLogSetup.RetentionDays"/> (365 si no hay configuración; 0, ninguna). Borra por lotes con SQL
/// directo, así no bloquea la tabla ni pasa por los ganchos que impiden borrar entradas a mano.
/// </summary>
public sealed class ChangeLogRetention(EnvironmentRegistry registry, IServiceScopeFactory scopes, TimeProvider time, ILogger<ChangeLogRetention> logger)
{
    public const string RecurringJobId = "dotfoundry:change-log-retention";

    /// <summary>Filas por sentencia.</summary>
    public const int BatchSize = 10_000;

    [Hangfire.AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        foreach (var runtime in registry.Environments.Where(e => !e.IsControlPlane))
        {
            try
            {
                var removed = await CleanAsync(runtime, cancellationToken);
                if (removed > 0)
                    logger.LogInformation("Change log retention of {Environment}: {Count} entries removed.", runtime.Name, removed);
            }
            catch (Npgsql.NpgsqlException ex)
            {
                logger.LogError(ex, "Change log retention of {Environment} failed.", runtime.Name);
            }
        }
    }

    /// <summary>Una pasada sobre un entorno; devuelve las entradas borradas.</summary>
    public async Task<int> CleanAsync(EnvironmentRuntime runtime, CancellationToken cancellationToken = default)
    {
        await using var scope = runtime.CreateScope(scopes);
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        return await CleanAsync(factory, null, cancellationToken);
    }

    /// <summary>
    /// Borra lo anterior a <paramref name="retentionDays"/> días (sin indicarlo, los de la configuración) en la base de
    /// <paramref name="factory"/>. Devuelve las entradas borradas.
    /// </summary>
    public async Task<int> CleanAsync(IDbContextFactory<PlatformDbContext> factory, int? retentionDays, CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        if (context.Metadata.FindTable(typeof(ChangeLogEntry)) is null) return 0;
        var days = retentionDays ?? (await context.Set<ChangeLogSetup>().AsNoTracking().FirstOrDefaultAsync(cancellationToken))?.RetentionDays ?? ChangeLogDefaults.RetentionDays;
        if (days <= 0) return 0;
        var cutoff = time.GetUtcNow().AddDays(-days);
        var total = 0;
        while (true)
        {
            var sql = $"delete from {ChangeLogQueue.QualifiedTable} where entry_id in (select entry_id from {ChangeLogQueue.QualifiedTable} where changed_at < {{0}} limit {BatchSize})";
            var removed = await context.Database.ExecuteSqlRawAsync(sql, [cutoff], cancellationToken);
            total += removed;
            if (removed < BatchSize) return total;
        }
    }
}
