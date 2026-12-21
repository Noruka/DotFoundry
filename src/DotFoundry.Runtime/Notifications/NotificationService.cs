using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Notifications;
using DotFoundry.Pages;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Notifications;

/// <summary>
/// <see cref="INotifications"/> on the sender's unit of work (the action, subscriber or job): the message is a
/// <see cref="UserNotificationEntry"/> row in its transaction, and on commit the recipient's open tabs are told
/// (<see cref="NotificationSignals"/>). The inbox belongs to the platform: sending does not require table permissions
/// from the sender.
/// </summary>
public sealed class NotificationService(PlatformDbContext db, IServiceProvider services) : INotifications
{
    public Task<int> SendAsync(string userCode, string message, TableEntity? record = null, CancellationToken cancellationToken = default)
        => SendAsync(userCode, new UserNotification(message) { Record = record }, cancellationToken);

    public async Task<int> SendAsync(string userCode, UserNotification notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (db.Metadata.FindTable(typeof(UserNotificationEntry)) is null)
            throw new InvalidOperationException("The notification tables are not installed in this environment.");
        var recipient = await RecipientAsync(userCode, cancellationToken);
        if (notification.Message.Length > UserNotification.MaxMessageLength || notification.Detail?.Length > UserNotification.MaxDetailLength)
            throw new PlatformException(T("A notification takes at most {0} characters, and its detail {1}. ({2})",
                UserNotification.MaxMessageLength, UserNotification.MaxDetailLength, NotificationErrors.TooLong));

        string? sourceTable = null;
        Guid? sourceRecord = null;
        if (notification.Record is { } record && db.Metadata.FindTable(record.GetType()) is { } table && record.SystemId != Guid.Empty)
        {
            sourceTable = (table.Extends ?? table).QualifiedName;
            sourceRecord = record.SystemId;
        }
        string? page = null, filters = null;
        if (notification.Page is { } pageType)
        {
            var target = db.Metadata.Pages.FirstOrDefault(p => p.ClrType == pageType)
                ?? throw new PlatformException(T("{0} is not an installed page: the notification cannot open it. ({1})", pageType.Name, NotificationErrors.InvalidPage));
            if (target.Kind == PageKind.Card && sourceRecord is null)
                throw new PlatformException(T("{0} is a card: the notification needs a saved record to open on it. ({1})", target.Caption, NotificationErrors.InvalidPage));
            page = target.Name;
            if (notification.Filters is { Count: > 0 } given)
            {
                foreach (var field in given.Keys.Where(f => target.Table.FindField(f) is null))
                    throw new PlatformException(T("{0} has no field {1} to filter on.", target.Caption, field) + $" ({NotificationErrors.InvalidPage})");
                filters = JsonSerializer.Serialize(given);
            }
        }

        var sender = services.GetService<ICurrentUser>();
        var entry = new UserNotificationEntry
        {
            UserCode = recipient,
            Message = notification.Message,
            Detail = string.IsNullOrWhiteSpace(notification.Detail) ? null : notification.Detail,
            Company = db.CurrentCompany,
            SourceTable = sourceTable,
            SourceRecord = sourceRecord,
            Page = page,
            Filters = filters,
            SentAt = (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow(),
            SentBy = Truncate(sender?.UserCode ?? (sender?.UserId == Guid.Empty ? null : sender?.DisplayName), 100),
        };
        db.Add(entry);
        await db.SaveChangesAsync(cancellationToken);
        if (services.GetService<NotificationSignals>() is { } signals && services.GetService<Environments.EnvironmentAccessor>()?.Current is { } environment)
            db.OnCommitted(() => signals.Publish(NotificationSignals.KeyOf(environment), recipient));
        return entry.EntryNo;
    }

    /// <summary>The recipient's code as the directory spells it; without a directory (a test without security), the code given.</summary>
    private async Task<string> RecipientAsync(string userCode, CancellationToken cancellationToken)
    {
        var code = userCode?.Trim() ?? string.Empty;
        var directory = services.GetService<IUserDirectory>();
        var user = code.Length == 0 ? null : directory is null ? new PlatformUser(code, code, null) : await directory.FindAsync(code, cancellationToken);
        return user?.Code ?? throw new PlatformException(T("There is no user {0} to notify. ({1})", code, NotificationErrors.UnknownUser));
    }

    private static string? Truncate(string? text, int length) => text is null || text.Length <= length ? text : text[..length];
}
