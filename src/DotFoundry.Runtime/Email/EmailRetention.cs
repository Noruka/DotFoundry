using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime.Email;

/// <summary>
/// La limpieza de la bandeja de salida (03/12/2026): cada noche, en todos los entornos, borra los correos enviados y cancelados
/// de hace más de <see cref="EmailSetup.RetentionDays"/> días (90 sin configuración; 0, ninguno). Sus adjuntos se borran con
/// ellos y sus archivos los recoge la limpieza diaria del almacenamiento. Los fallidos se quedan.
/// </summary>
public sealed class EmailRetention(EnvironmentRegistry registry, IServiceScopeFactory scopes, TimeProvider time, ILogger<EmailRetention> logger)
{
    public const string RecurringJobId = "dotfoundry:email-retention";

    [Hangfire.AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        foreach (var runtime in registry.Environments.Where(e => !e.IsControlPlane))
        {
            try
            {
                await using var scope = runtime.CreateScope(scopes);
                var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
                var removed = await CleanAsync(factory, null, cancellationToken);
                if (removed > 0)
                    logger.LogInformation("Email outbox retention of {Environment}: {Count} emails removed.", runtime.Name, removed);
            }
            catch (Npgsql.NpgsqlException ex)
            {
                logger.LogError(ex, "Email outbox retention of {Environment} failed.", runtime.Name);
            }
        }
    }

    /// <summary>Borra lo enviado o cancelado antes de <paramref name="retentionDays"/> días (sin indicarlo, los de la configuración).</summary>
    public async Task<int> CleanAsync(IDbContextFactory<PlatformDbContext> factory, int? retentionDays, CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        if (context.Metadata.FindTable(typeof(EmailOutboxEntry)) is null) return 0;
        var days = retentionDays ?? (await context.Set<EmailSetup>().AsNoTracking().FirstOrDefaultAsync(cancellationToken))?.RetentionDays ?? EmailDefaults.RetentionDays;
        if (days <= 0) return 0;
        var cutoff = time.GetUtcNow().AddDays(-days);
        // Los adjuntos se van por la clave foránea con borrado en cascada.
        return await context.Set<EmailOutboxEntry>()
            .Where(e => e.Status == EmailStatus.Sent && e.SentAt < cutoff || e.Status == EmailStatus.Cancelled && e.QueuedAt < cutoff)
            .ExecuteDeleteAsync(cancellationToken);
    }
}
