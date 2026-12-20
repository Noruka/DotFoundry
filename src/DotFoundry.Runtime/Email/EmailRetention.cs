using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime.Email;

/// <summary>
/// Outbox cleanup: every night, in the control plane (the instance's own emails) and all environments, deletes sent and canceled emails older than
/// <see cref="EmailSetup.RetentionDays"/> days (90 without setup; 0 deletes none). Their attachments are deleted with them
/// and the files are collected by the daily storage cleanup. Failed emails are kept.
/// </summary>
public sealed class EmailRetention(EnvironmentRegistry registry, IServiceScopeFactory scopes, TimeProvider time, ILogger<EmailRetention> logger)
{
    public const string RecurringJobId = "dotfoundry:email-retention";

    [Hangfire.AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        foreach (var runtime in registry.Environments.Where(e => !e.IsControlPlane).Prepend(registry.ControlPlane))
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

    /// <summary>Deletes sent or canceled emails older than <paramref name="retentionDays"/> days (if omitted, the configured days).</summary>
    public async Task<int> CleanAsync(IDbContextFactory<PlatformDbContext> factory, int? retentionDays, CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        if (context.Metadata.FindTable(typeof(EmailOutboxEntry)) is null) return 0;
        var days = retentionDays ?? (await context.Set<EmailSetup>().AsNoTracking().FirstOrDefaultAsync(cancellationToken))?.RetentionDays ?? EmailDefaults.RetentionDays;
        if (days <= 0) return 0;
        var cutoff = time.GetUtcNow().AddDays(-days);
        // Attachments go through the foreign key's cascade delete.
        return await context.Set<EmailOutboxEntry>()
            .Where(e => e.Status == EmailStatus.Sent && e.SentAt < cutoff || e.Status == EmailStatus.Cancelled && e.QueuedAt < cutoff)
            .ExecuteDeleteAsync(cancellationToken);
    }
}
