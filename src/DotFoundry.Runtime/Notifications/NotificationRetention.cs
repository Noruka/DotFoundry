using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime.Notifications;

/// <summary>
/// Inbox cleanup: every night, in all environments, deletes user notifications sent more than
/// <see cref="PlatformOptions.NotificationRetentionDays"/> days ago, read or not (0 keeps them all).
/// </summary>
public sealed class NotificationRetention(EnvironmentRegistry registry, IServiceScopeFactory scopes, PlatformOptions options, TimeProvider time,
    ILogger<NotificationRetention> logger)
{
    public const string RecurringJobId = "dotfoundry:notification-retention";

    [Hangfire.AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        foreach (var runtime in registry.Environments.Where(e => !e.IsControlPlane))
        {
            try
            {
                await using var scope = runtime.CreateScope(scopes);
                var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
                var removed = await CleanAsync(factory, options.NotificationRetentionDays, cancellationToken);
                if (removed > 0)
                    logger.LogInformation("Notification retention of {Environment}: {Count} notifications removed.", runtime.Name, removed);
            }
            catch (Npgsql.NpgsqlException ex)
            {
                logger.LogError(ex, "Notification retention of {Environment} failed.", runtime.Name);
            }
        }
    }

    /// <summary>Deletes notifications sent more than <paramref name="retentionDays"/> days ago.</summary>
    public async Task<int> CleanAsync(IDbContextFactory<PlatformDbContext> factory, int retentionDays, CancellationToken cancellationToken = default)
    {
        if (retentionDays <= 0) return 0;
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        if (context.Metadata.FindTable(typeof(UserNotificationEntry)) is null) return 0;
        var cutoff = time.GetUtcNow().AddDays(-retentionDays);
        return await context.Set<UserNotificationEntry>().Where(n => n.SentAt < cutoff).ExecuteDeleteAsync(cancellationToken);
    }
}
