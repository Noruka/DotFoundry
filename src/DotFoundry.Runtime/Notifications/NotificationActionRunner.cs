using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Notifications;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Notifications;

/// <summary>
/// Runs a notice's handler (<see cref="NotificationAction.Run{THandler}"/>) when the user presses its button: its own
/// <see cref="UnitOfWorkScope"/> and extension execution, with the user's permissions plus the indirect ones the handler
/// class declares. The notice's record is read again there. Errors surface as with an action (<see cref="UserErrors"/>).
/// </summary>
public sealed class NotificationActionRunner(IDbContextFactory<PlatformDbContext> factory, IServiceProvider? services = null, Environments.EnvironmentAccessor? session = null,
    Microsoft.Extensions.Logging.ILogger<NotificationActionRunner>? logger = null)
{
    private readonly Microsoft.Extensions.Logging.ILogger _logger = (Microsoft.Extensions.Logging.ILogger?)logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    public async Task RunAsync(PageNotification notification, RunNotificationAction action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        ArgumentNullException.ThrowIfNull(action);
        try
        {
            await using var scope = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
            var db = scope.Context;
            // A handler from an extension that is no longer installed (or was updated since the notice) does not run.
            if (!typeof(INotificationHandler).IsAssignableFrom(action.HandlerType) || action.HandlerType.IsAbstract || !db.Metadata.Extensions.Any(e => e.Assembly == action.HandlerType.Assembly))
                throw new PlatformException(T("'{0}' can no longer run: its extension is not installed.", action.Caption) + $" ({NotificationErrors.ActionUnavailable})");
            await using var execution = Extensibility.ExtensionExecution.Begin(db, services ?? Extensibility.ExtensionExecution.EmptyHost, session?.Current.Services);
            var instance = (INotificationHandler)execution.CreateInstance(action.HandlerType);
            var frame = execution.EnterCode(action.HandlerType.GetMethod(nameof(INotificationHandler.RunAsync)), action.HandlerType);
            try
            {
                await instance.RunAsync(new Context(notification, db, execution.Data, cancellationToken));
                frame?.Check();
            }
            finally
            {
                frame?.Dispose();
            }
            await scope.CompleteAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not PlatformException && UserErrors.Translate(ex, _logger, action.Caption) is { } translated)
        {
            throw translated;
        }
    }

    private sealed class Context(PageNotification notification, PlatformDbContext db, IDataContext data, CancellationToken cancellationToken) : NotificationHandlerContext
    {
        public override PageNotification Notification => notification;
        public override IDataContext Data => data;
        public override CancellationToken CancellationToken => cancellationToken;

        public override async Task<TableEntity?> RecordAsync()
        {
            if (notification.Record is not { } record || db.Metadata.FindTable(record.GetType()) is not { } table) return null;
            if (CodeFrame.Current is { } frame && frame.Db == db) frame.Require(table.ClrType, DotFoundry.Security.TablePermission.Read);
            var id = record.SystemId;
            var row = await db.Query(table).FirstOrDefaultAsync(r => r.SystemId == id, cancellationToken);
            if (row is not null) await db.Data.LoadExtensionsAsync(row, cancellationToken);
            return row;
        }
    }
}
