using System.Diagnostics;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Actions;

/// <summary>What the action asked the UI to do after succeeding: notifications and pages to open on top.</summary>
public sealed record ActionOutcome(IReadOnlyList<string> Messages, IReadOnlyList<PageOpenRequest> Opens)
{
    /// <summary>The address the action asked to open (<see cref="ActionContext.Hyperlink"/>), or null.</summary>
    public string? Link { get; init; }

    /// <summary>The texts the action asked to show in a dialog (<see cref="ActionContext.Show"/>).</summary>
    public IReadOnlyList<ActionDialog> Dialogs { get; init; } = [];

    /// <summary>The file the action asked to download (<see cref="ActionContext.Download"/>), or null.</summary>
    public ActionFile? Download { get; init; }
}

/// <summary>Which rows an action runs on: a filter (selection by ids or the list filters) and how many it covers.</summary>
public sealed record ActionTarget(IReadOnlyList<ListFilter> Filters, int Count)
{
    public static readonly ActionTarget None = new([], 0);

    /// <summary>
    /// On a worksheet, the fixed filters of the open batch (and user): the action receives all its lines in
    /// <c>ActionContext.Batch</c>, whether or not there is a selection.
    /// </summary>
    public IReadOnlyList<ListFilter> Batch { get; init; } = [];

    /// <summary>On a worksheet, the key of the open batch (<c>ActionContext.BatchKey</c>).</summary>
    public string? BatchKey { get; init; }

    /// <summary>A single row (the card, or the only selected row).</summary>
    public static ActionTarget Record(TableMetadata table, Guid systemId) => new([TableService.BySystemId(table, [systemId])], 1);

    /// <summary>The rows selected by id.</summary>
    public static ActionTarget Rows(TableMetadata table, IReadOnlyCollection<Guid> systemIds) => new([TableService.BySystemId(table, systemIds)], systemIds.Count);
}

/// <summary>An action the user cannot run; the UI shows it as a business error.</summary>
public sealed class ActionNotAllowedException(PageActionMetadata action) : PlatformException(T("You are not allowed to run '{0}'.", action.Caption));

/// <summary>
/// The action failed after committing part of its work (<c>IDataContext.CommitAsync</c>): the committed part stays, so the
/// UI reloads the page as well as showing the error.
/// </summary>
public sealed class PartlyCommittedException(string message, Exception inner) : PlatformException(message)
{
    public Exception Cause { get; } = inner;
}

/// <summary>
/// Runs a page action: checks the permission, opens a <see cref="UnitOfWorkScope"/>, loads the tracked row or selection in
/// that context, instantiates the class that declares the action, calls the method and commits. If the method throws, the
/// transaction is rolled back and the exception propagates to the UI.
/// </summary>
public sealed class PageActionRunner(IDbContextFactory<PlatformDbContext> factory, ICurrentUser user, IPageActionAuthorizer authorizer, TimeProvider time, IServiceProvider? services = null, Environments.EnvironmentAccessor? session = null, TableService? tables = null, Microsoft.Extensions.Logging.ILogger<PageActionRunner>? logger = null, Pages.PageStateStore? pageState = null)
{
    private readonly Microsoft.Extensions.Logging.ILogger _logger = (Microsoft.Extensions.Logging.ILogger?)logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    /// <summary>Whether the current user can see and run the action (the UI hides the ones they cannot).</summary>
    public ValueTask<bool> IsAllowedAsync(PageMetadata page, PageActionMetadata action, CancellationToken cancellationToken = default)
        => authorizer.IsAllowedAsync(page, action, user, cancellationToken);

    /// <summary>Whether the action has something to run on: one row for <see cref="ActionScope.Record"/>, at least one for <see cref="ActionScope.Selection"/>.</summary>
    public static bool IsEnabled(PageActionMetadata action, ActionTarget target) => action.Scope switch
    {
        ActionScope.Record => target.Count == 1,
        ActionScope.Selection => target.Count >= 1,
        _ => true,
    };

    /// <summary>
    /// Whether the action is shown (<see cref="PageActionAttribute.Visible"/>) and enabled (<see cref="PageActionAttribute.Enabled"/>).
    /// A <c>bool M()</c> condition ignores the row and applies without one (a page variable or state); a <c>bool M(T)</c>
    /// condition is evaluated in memory on the loaded row and does not restrict anything without a row. Both are evaluated on
    /// an instance of the action's class.
    /// </summary>
    public (bool Visible, bool Enabled) Availability(PageActionMetadata action, TableEntity? record)
    {
        if (action.EnabledWhen is null && action.VisibleWhen is null)
            return (true, true);
        var instance = Extensibility.ExtensionExecution.Current?.CreateInstance(action.TargetType) ?? Activator.CreateInstance(action.TargetType)!;
        pageState?.Restore(instance);
        var visible = Holds(action.VisibleWhen, instance, record);
        return (visible, visible && Holds(action.EnabledWhen, instance, record));
    }

    private static bool IsAvailable(PageActionMetadata action, object instance, TableEntity? record)
        => Holds(action.VisibleWhen, instance, record) && Holds(action.EnabledWhen, instance, record);

    /// <summary>Whether the condition leaves the action visible or enabled; no condition means always. A row condition without a row does not restrict.</summary>
    private static bool Holds(MethodInfo? condition, object instance, TableEntity? record)
        => condition is null || Evaluate(condition, instance, record) is not false;

    private static bool? Evaluate(MethodInfo condition, object instance, TableEntity? record)
    {
        // With a parameter it is a row condition: it cannot be evaluated without a row.
        if (condition.GetParameters().Length == 1 && record is null)
            return null;
        try
        {
            return (bool)condition.Invoke(instance, condition.GetParameters().Length == 1 ? [record] : [])!;
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e.InnerException);
            throw;
        }
    }

    /// <summary>
    /// Runs the action. <paramref name="file"/> is the file the user picked for an action that receives one
    /// (<see cref="PageActionMetadata.NeedsFile"/>); without it, that action does not run. <paramref name="options"/> are the
    /// options the user filled in (<see cref="PageActionMetadata.Options"/>); without them, the action gets their defaults.
    /// </summary>
    /// <remarks>
    /// Every error surfaces as a <see cref="PlatformException"/>: business errors as is, a concurrency conflict as
    /// <see cref="ConcurrentChangeException"/>, PostgreSQL errors translated and unexpected ones as
    /// <see cref="UnexpectedErrorException"/> with an id in the log (<see cref="UserErrors"/>); only cancellation passes through.
    /// </remarks>
    public Task<ActionOutcome> RunAsync(PageMetadata page, PageActionMetadata action, ActionTarget target, CancellationToken cancellationToken = default, ActionFile? file = null, TableEntity? options = null)
        => RunAsync(page, action, target, fillOptions: null, cancellationToken, file, options);

    /// <summary>
    /// Runs the action after <paramref name="fillOptions"/> has filled its options inside the action's transaction, so what
    /// option validation writes is kept only if the action succeeds (the API, which receives the options with the call).
    /// </summary>
    internal async Task<ActionOutcome> RunAsync(PageMetadata page, PageActionMetadata action, ActionTarget target, Func<TableEntity, Task>? fillOptions, CancellationToken cancellationToken = default, ActionFile? file = null, TableEntity? options = null)
    {
        // Misusing the runner (options of another action) is a programming error: it propagates as is.
        if (options is not null && (action.Options is null || options.GetType() != action.Options.ClrType))
            throw new ArgumentException($"'{action.Name}' does not receive a {options.GetType().Name}.", nameof(options));
        // Closing the session cancels the action, also one that only looks at its token.
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, (services?.GetService(typeof(Debugging.ExecutionOrigin)) as Debugging.ExecutionOrigin)?.Closed ?? CancellationToken.None);
        cancellationToken = stopping.Token;
        var model = session?.Current.Models.Current;
        using var telemetry = Telemetry.TelemetryContext.Enter(services, model, Telemetry.ExtensionTelemetry.ExtensionOf(model, action.TargetType), $"{page.SourceCaption} · {action.SourceCaption}");
        var started = Stopwatch.GetTimestamp();
        var succeeded = false;
        try
        {
            var outcome = await RunCoreAsync(page, action, target, cancellationToken, file, options, fillOptions);
            succeeded = true;
            return outcome;
        }
        catch (Exception ex) when (ex is not PlatformException and not PartlyCommittedException && UserErrors.Translate(ex, _logger, $"{page.Caption} · {action.Caption}") is { } translated)
        {
            throw translated;
        }
        finally
        {
            if (telemetry is { Extension: { } extension } && Stopwatch.GetElapsedTime(started) is var elapsed && elapsed >= telemetry.Hub.Options.LongRunningAction)
                telemetry.Hub.Emit(new Telemetry.TelemetryEvent(Telemetry.TelemetrySignals.LongRunningAction,
                    $"{telemetry.Operation} took {elapsed.TotalSeconds:0.0} s.", DotFoundry.Telemetry.TelemetrySeverity.Warning)
                {
                    Extension = extension,
                    Dimensions = new Dictionary<string, string>
                    {
                        ["page"] = page.Name, ["action"] = action.Name, ["operation"] = telemetry.Operation,
                        ["durationMs"] = ((long)elapsed.TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture),
                        ["succeeded"] = succeeded ? "true" : "false",
                    },
                });
        }
    }

    private async Task<ActionOutcome> RunCoreAsync(PageMetadata page, PageActionMetadata action, ActionTarget target, CancellationToken cancellationToken, ActionFile? file, TableEntity? options, Func<TableEntity, Task>? fillOptions)
    {
        if (options is not null && (action.Options is null || options.GetType() != action.Options.ClrType))
            throw new ArgumentException($"'{action.Name}' does not receive a {options.GetType().Name}.", nameof(options));
        options ??= action.Options is { } optionsTable ? NewOptions(optionsTable) : null;
        if (!await authorizer.IsAllowedAsync(page, action, user, cancellationToken))
            throw new ActionNotAllowedException(action);
        if (!IsEnabled(action, target))
            throw new PlatformException(action.Scope == ActionScope.Record ? T("'{0}' needs exactly one row.", action.Caption) : T("'{0}' needs at least one row.", action.Caption));
        if (action.NeedsFile && file is null)
            throw new PlatformException(T("'{0}' needs a file.", action.Caption));
        if (file is not null && file.Content.LongLength > action.MaxFileSize)
            throw new PlatformException(T("The file {0} is larger than {1} MB.", file.Name, Math.Max(1, action.MaxFileSize / 1024 / 1024)));

        using var me = FilterExpression.ForUser(user.UserCode);
        // Inside a TableService transaction (an atomic $batch group) the action joins it and does not commit: whoever opened it
        // does. Otherwise the action is its own transaction.
        var shared = TableService.CurrentTransaction;
        await using var own = shared is null ? await UnitOfWorkScope.BeginAsync(factory, cancellationToken) : null;
        var db = shared ?? own!.Context;
        // Extension code execution: resolves the action's services and whatever event subscribers request.
        await using var execution = Extensibility.ExtensionExecution.Begin(db, services ?? Extensibility.ExtensionExecution.EmptyHost, session?.Current.Services);
        var commitDenied = db.CommitDenied;
        if (action.NoCommit)
            db.CommitDenied ??= T("'{0}' does not allow committing midway: it saves everything or nothing.", action.Caption) + $" ({ProtectedExecutionErrors.CommitNotAllowed})";
        try
        {
            if (fillOptions is not null && options is not null)
                using (TableService.Enlist(own))
                    await fillOptions(options);
            return await RunInContextAsync(page, action, target, file, options, db, own, execution, cancellationToken);
        }
        catch (Exception ex) when (db.Committed && ex is not OperationCanceledException)
        {
            var translated = ex as PlatformException ?? UserErrors.Translate(ex, _logger, $"{page.Caption} · {action.Caption}");
            throw new PartlyCommittedException(translated?.Message ?? ex.Message, ex);
        }
        finally
        {
            db.CommitDenied = commitDenied;
        }
    }

    private async Task<ActionOutcome> RunInContextAsync(PageMetadata page, PageActionMetadata action, ActionTarget target, ActionFile? file, TableEntity? options, PlatformDbContext db, UnitOfWorkScope? own, Extensibility.ExtensionExecution execution, CancellationToken cancellationToken)
    {
        var context = await BuildContextAsync(page.Table, action, target, db, cancellationToken);

        var instance = execution.CreateInstance(action.TargetType)
            ?? throw new InvalidOperationException($"'{action.TargetType.FullName}' could not be instantiated.");
        // Page state: the action sees it, and its changes are kept if the action succeeds.
        pageState?.Restore(instance);
        // Enabled/Visible are checked here too, on the freshly read row (if any): the UI only disables the button.
        if ((action.EnabledWhen ?? action.VisibleWhen) is not null && !IsAvailable(action, instance, RecordOf(context) as TableEntity))
            throw new PlatformException(T("'{0}' is not available for this row.", action.Caption));
        var arguments = action.Parameters.Select((p, i) => p switch { ActionParameter.File => file, ActionParameter.Options => options, _ => Argument(p, action.ParameterTypes[i], context, execution, action.TargetType, cancellationToken) }).ToArray();
        // Subscribers from other extensions run before the action: they can reject it by throwing or replace it with Handled.
        var model = db.Metadata;
        async Task RunAsync()
        {
            var actionEvent = new Events.PageActionEvent(page.ClrType, action.Name, Events.ActionEvent.OnBefore);
            if (!await RaiseAsync(model.SubscribersOf(page.ClrType, action.Name, Events.ActionEvent.OnBefore), actionEvent, context, execution, cancellationToken))
                await InvokeActionAsync(action, instance, arguments, execution);
            await RaiseAsync(model.SubscribersOf(page.ClrType, action.Name, Events.ActionEvent.OnAfter),
                new Events.PageActionEvent(page.ClrType, action.Name, Events.ActionEvent.OnAfter) { Handled = actionEvent.Handled }, context, execution, cancellationToken);
        }
        if (action.Collects(page))
        {
            // The changes are written while still collecting, so the field rules report all their errors too; with errors
            // already noted they are not written (a database error would hide them) and the action is rolled back.
            await ErrorCollector.CollectAsync(async () =>
            {
                await RunAsync();
                if (ErrorCollector.Count == 0) await db.SaveChangesAsync(cancellationToken);
            });
        }
        else
        {
            await RunAsync();
        }

        if (own is not null) await own.CompleteAsync(cancellationToken);
        else await db.SaveChangesAsync(cancellationToken);
        pageState?.Capture(instance);
        return new ActionOutcome(context.Messages, context.Opens) { Link = context.Link, Dialogs = context.Dialogs, Download = context.DownloadFile };
    }

    /// <summary>The subscribers for an action moment, in order; in <c>OnBefore</c>, the first one that sets <c>Handled</c> stops the chain. Returns whether it was handled.</summary>
    private static async Task<bool> RaiseAsync(IEnumerable<SubscriberMetadata> subscribers, Events.PageActionEvent actionEvent, ActionContext context, Extensibility.ExtensionExecution execution, CancellationToken cancellationToken)
    {
        foreach (var subscriber in subscribers)
        {
            await Extensibility.EventDispatcher.InvokeAsync(subscriber, execution, RecordOf(context) as TableEntity, actionEvent, null, cancellationToken, SelectedOf(context), context);
            if (actionEvent.When == Events.ActionEvent.OnBefore && actionEvent.Handled) return true;
        }
        return actionEvent.Handled;
    }

    /// <summary>The action method, with the actor's permissions plus the indirect ones it declares.</summary>
    private static async Task InvokeActionAsync(PageActionMetadata action, object instance, object?[] arguments, Extensibility.ExtensionExecution execution)
    {
        var frame = execution.EnterCode(action.Method, action.TargetType);
        try
        {
            object? result;
            try
            {
                result = action.Method.Invoke(instance, arguments);
            }
            catch (TargetInvocationException e) when (e.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e.InnerException);
                throw;
            }
            switch (result)
            {
                case Task task: await task; break;
                case ValueTask valueTask: await valueTask; break;
            }
            frame?.Check();
        }
        finally
        {
            frame?.Dispose();
        }
    }

    private static object? Argument(ActionParameter parameter, Type type, ActionContext context, Extensibility.ExtensionExecution execution, Type caller, CancellationToken cancellationToken) => parameter switch
    {
        ActionParameter.Context => context,
        ActionParameter.Record => RecordOf(context),
        ActionParameter.Selected => SelectedOf(context),
        ActionParameter.Data => context.Data,
        ActionParameter.User => context.User,
        ActionParameter.CancellationToken => cancellationToken,
        ActionParameter.Service => execution.GetRequiredServiceFor(type, caller),
        _ => throw new ArgumentOutOfRangeException(nameof(parameter)),
    };

    /// <summary>New options, with the defaults C# gives in the class.</summary>
    public static TableEntity NewOptions(TableMetadata options) => (TableEntity)Activator.CreateInstance(options.ClrType)!;

    private static object? RecordOf(ActionContext context) => context.GetType().GetProperty(nameof(ActionContext<TableEntity>.Record))!.GetValue(context);
    private static object SelectedOf(ActionContext context) => context.GetType().GetProperty(nameof(ActionContext<TableEntity>.Selected))!.GetValue(context)!;

    private async Task<ActionContext> BuildContextAsync(TableMetadata table, PageActionMetadata action, ActionTarget target, PlatformDbContext db, CancellationToken cancellationToken)
    {
        var method = typeof(PageActionRunner).GetMethod(nameof(BuildTypedContextAsync), BindingFlags.NonPublic | BindingFlags.Instance)!.MakeGenericMethod(table.ClrType);
        return await (Task<ActionContext>)method.Invoke(this, [table, action, target, db, cancellationToken])!;
    }

    private async Task<ActionContext> BuildTypedContextAsync<TEntity>(TableMetadata table, PageActionMetadata action, ActionTarget target, PlatformDbContext db, CancellationToken cancellationToken)
        where TEntity : TableEntity
    {
        var now = time.GetUtcNow();
        if (table.IsVirtual)
        {
            // A virtual table: rows come from its source (untracked; the action saves through the services it uses).
            var rows = target.Count == 0 || tables is null ? [] : (await tables.ListAsync(table, new ListQuery { Filters = target.Filters }, count: false, cancellationToken)).Items.Cast<TEntity>().ToList();
            TEntity? row = null;
            if (action.Scope == ActionScope.Record || (action.Parameters.Contains(ActionParameter.Record) && target.Count == 1))
                row = rows.Count > 0 ? rows[0] : throw new PlatformException(T("The row no longer exists. It may have been deleted by someone else."));
            return new ActionContext<TEntity>(Extensibility.ExtensionExecution.Current?.Db == db ? Extensibility.ExtensionExecution.Current.Data : db.Data, user, row, rows.AsQueryable(), target.Count, cancellationToken);
        }
        var selected = target.Count == 0
            ? db.Set<TEntity>().Where(_ => false)
            : (IQueryable<TEntity>)TableQuery.Where(db.Set<TEntity>(), table, target.Filters, now, db.Query);
        TEntity? record = null;
        if (action.Scope == ActionScope.Record || (action.Parameters.Contains(ActionParameter.Record) && target.Count == 1))
        {
            // The row with its calculated fields and table extension rows, tracked in the unit of work.
            var rows = await FlowFields.LoadAsync(selected, table, db.Query, cancellationToken);
            record = rows.Count > 0 ? (TEntity)rows[0] : throw new PlatformException(T("The row no longer exists. It may have been deleted by someone else."));
        }
        var batch = target.Batch.Count == 0
            ? db.Set<TEntity>().Where(_ => false)
            : (IQueryable<TEntity>)TableQuery.Where(db.Set<TEntity>(), table, target.Batch, now, db.Query);
        return new ActionContext<TEntity>(Extensibility.ExtensionExecution.Current?.Db == db ? Extensibility.ExtensionExecution.Current.Data : db.Data, user, record, selected, target.Count, cancellationToken)
        {
            Batch = batch,
            BatchKey = target.BatchKey,
        };
    }
}
