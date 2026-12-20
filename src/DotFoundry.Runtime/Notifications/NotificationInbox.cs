using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;

namespace DotFoundry.Runtime.Notifications;

/// <summary>
/// The current environment's inbox and hidden notices for the shell (the bell and the notification bar): each call is
/// its own short unit of work and only touches the given user's rows. In an environment without the notification tables
/// (the admin center) it reads nothing and writes nothing.
/// </summary>
public sealed class NotificationInbox(IDbContextFactory<PlatformDbContext> factory, TimeProvider time, NotificationSignals signals,
    Environments.EnvironmentAccessor? session = null)
{
    /// <summary>How many unread messages the user has.</summary>
    public async Task<int> UnreadCountAsync(string userCode, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        if (!Installed(db)) return 0;
        return await db.Set<UserNotificationEntry>().CountAsync(n => n.UserCode == userCode && n.ReadAt == null, cancellationToken);
    }

    /// <summary>The user's latest messages, newest first.</summary>
    public async Task<IReadOnlyList<UserNotificationEntry>> LatestAsync(string userCode, int take, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        if (!Installed(db)) return [];
        return await db.Set<UserNotificationEntry>().AsNoTracking().Where(n => n.UserCode == userCode)
            .OrderByDescending(n => n.EntryNo).Take(take).ToListAsync(cancellationToken);
    }

    /// <summary>Marks one of the user's messages read (no change if it already was).</summary>
    public Task MarkReadAsync(string userCode, int entryNo, CancellationToken cancellationToken = default)
        => MarkAsync(userCode, entryNo, cancellationToken);

    /// <summary>Marks all the user's messages read.</summary>
    public Task MarkAllReadAsync(string userCode, CancellationToken cancellationToken = default)
        => MarkAsync(userCode, null, cancellationToken);

    private async Task MarkAsync(string userCode, int? entryNo, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        if (!Installed(db)) return;
        var now = time.GetUtcNow();
        var changed = await db.Set<UserNotificationEntry>()
            .Where(n => n.UserCode == userCode && n.ReadAt == null && (entryNo == null || n.EntryNo == entryNo))
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, now), cancellationToken);
        // The user's other tabs update their count.
        if (changed > 0 && session?.Current is { } environment)
            signals.Publish(NotificationSignals.KeyOf(environment), userCode);
    }

    /// <summary>The ids of the page notices the user chose not to see again.</summary>
    public async Task<IReadOnlySet<string>> HiddenAsync(string userCode, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        if (!Installed(db)) return new HashSet<string>();
        var ids = await db.Set<HiddenNotification>().AsNoTracking().Where(h => h.UserCode == userCode).Select(h => h.NotificationId).ToListAsync(cancellationToken);
        return ids.ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>"Don't show again": hides the notice with that id for the user, keeping its text for "My settings".</summary>
    public async Task HideAsync(string userCode, string notificationId, string message, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var scope = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
            var db = scope.Context;
            if (!Installed(db) || await db.Set<HiddenNotification>().AnyAsync(h => h.UserCode == userCode && h.NotificationId == notificationId, cancellationToken))
                return;
            db.Add(new HiddenNotification
            {
                UserCode = userCode,
                NotificationId = notificationId,
                Message = message.Length > 500 ? message[..500] : message,
                HiddenAt = time.GetUtcNow(),
            });
            await scope.CompleteAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Hidden from another tab at the same time.
        }
    }

    private static bool Installed(PlatformDbContext db) => db.Metadata.FindTable(typeof(UserNotificationEntry)) is not null;
}
