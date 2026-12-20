using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Actions;

/// <summary>
/// Runs the fix of an error (<see cref="ErrorAction.Fix{TFix}"/>) when the user presses its button: its own
/// <see cref="UnitOfWorkScope"/> and extension execution, with the user's permissions plus the indirect ones the fix class
/// declares. The error's record is read again there. Errors surface as with an action (<see cref="UserErrors"/>).
/// </summary>
public sealed class ErrorFixRunner(IDbContextFactory<PlatformDbContext> factory, IServiceProvider? services = null, Environments.EnvironmentAccessor? session = null,
    Microsoft.Extensions.Logging.ILogger<ErrorFixRunner>? logger = null)
{
    private readonly Microsoft.Extensions.Logging.ILogger _logger = (Microsoft.Extensions.Logging.ILogger?)logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    public async Task RunAsync(UserError error, FixErrorAction fix, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(fix);
        try
        {
            await using var scope = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
            var db = scope.Context;
            // A fix from an extension that is no longer installed (or was updated since the error) does not run.
            if (!typeof(IErrorFix).IsAssignableFrom(fix.FixType) || fix.FixType.IsAbstract || !db.Metadata.Extensions.Any(e => e.Assembly == fix.FixType.Assembly))
                throw new PlatformException(T("'{0}' can no longer run: its extension is not installed.", fix.Caption) + $" ({UserErrorCodes.ActionUnavailable})");
            await using var execution = Extensibility.ExtensionExecution.Begin(db, services ?? Extensibility.ExtensionExecution.EmptyHost, session?.Current.Services);
            var instance = (IErrorFix)execution.CreateInstance(fix.FixType);
            var frame = execution.EnterCode(fix.FixType.GetMethod(nameof(IErrorFix.FixAsync)), fix.FixType);
            try
            {
                await instance.FixAsync(new Context(error, db, execution.Data, cancellationToken));
                frame?.Check();
            }
            finally
            {
                frame?.Dispose();
            }
            await scope.CompleteAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not PlatformException && UserErrors.Translate(ex, _logger, fix.Caption) is { } translated)
        {
            throw translated;
        }
    }

    private sealed class Context(UserError error, PlatformDbContext db, IDataContext data, CancellationToken cancellationToken) : ErrorFixContext
    {
        public override UserError Error => error;
        public override IDataContext Data => data;
        public override CancellationToken CancellationToken => cancellationToken;

        public override async Task<TableEntity?> RecordAsync()
        {
            if (error.Record is not { } record || db.Metadata.FindTable(record.GetType()) is not { } table) return null;
            if (CodeFrame.Current is { } frame && frame.Db == db) frame.Require(table.ClrType, DotFoundry.Security.TablePermission.Read);
            var id = record.SystemId;
            var row = await db.Query(table).FirstOrDefaultAsync(r => r.SystemId == id, cancellationToken);
            if (row is not null) await db.Data.LoadExtensionsAsync(row, cancellationToken);
            return row;
        }
    }
}
