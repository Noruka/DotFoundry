using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using DotFoundry.Data;
using DotFoundry.Dialogs;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Pages;

/// <summary>
/// Runs a page's triggers: <see cref="IOnOpenPage"/>, <see cref="IOnNewRecord{TEntity}"/>,
/// <see cref="IOnQueryClosePage{TEntity}"/> and the fields' <c>AssistEdit</c>. Each runs with a new page instance (with
/// its state, <see cref="PageStateStore"/>) inside an extension execution with its own unit of work: it commits except
/// in <c>OnNewRecord</c>, which always rolls back.
/// </summary>
public sealed class PageTriggerRunner(IDbContextFactory<PlatformDbContext> factory, ICurrentUser user, TimeProvider time, PageStateStore state,
    IServiceProvider? services = null, Environments.EnvironmentAccessor? session = null, ILogger<PageTriggerRunner>? logger = null)
{
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    /// <summary>The state of this circuit's pages.</summary>
    public PageStateStore State => state;

    /// <summary>
    /// On page open: forgets its previous state and, if it implements <see cref="IOnOpenPage"/>, runs it and returns the
    /// filters it requested. If it throws, the page does not open (the error surfaces as <see cref="PlatformException"/>).
    /// </summary>
    public async Task<IReadOnlyList<PageFilter>> OpenAsync(PageMetadata page, CancellationToken cancellationToken = default)
    {
        state.Reset(page.ClrType);
        if (!page.OnOpenPage) return [];
        OpenPageContext? opened = null;
        await RunAsync(page, page.ClrType, commit: true, typeof(IOnOpenPage).GetMethod(nameof(IOnOpenPage.OnOpenPageAsync))!, (instance, execution) =>
        {
            opened = new OpenPageContext(execution.Data, user, time.GetUtcNow(), Dialogs(execution, cancellationToken), cancellationToken);
            return ((IOnOpenPage)instance).OnOpenPageAsync(opened);
        }, cancellationToken);
        return opened?.Filters ?? [];
    }

    /// <summary>
    /// A new row on the page: <see cref="IOnNewRecord{TEntity}"/> fills it (database writes are rolled back) and the page
    /// state is attached. <paramref name="previous"/> is the row above in a list, null on a card.
    /// </summary>
    public async Task NewRecordAsync(PageMetadata page, TableEntity record, TableEntity? previous, CancellationToken cancellationToken = default)
    {
        if (page.OnNewRecord)
        {
            var trigger = typeof(IOnNewRecord<>).MakeGenericType(page.Table.ClrType);
            var method = trigger.GetMethod(nameof(IOnNewRecord<TableEntity>.OnNewRecordAsync))!;
            await RunAsync(page, page.ClrType, commit: false, method, (instance, execution) =>
                (Task)method.Invoke(instance, [record, previous, Context(execution, cancellationToken)])!, cancellationToken);
        }
        state.Stamp(page, [record]);
    }

    /// <summary>On leaving the page: false if <see cref="IOnQueryClosePage{TEntity}"/> asks to stay. Without the trigger, true.</summary>
    public async Task<bool> QueryCloseAsync(PageMetadata page, TableEntity? record, CancellationToken cancellationToken = default)
    {
        if (!page.OnQueryClosePage) return true;
        var trigger = typeof(IOnQueryClosePage<>).MakeGenericType(page.Table.ClrType);
        var method = trigger.GetMethod(nameof(IOnQueryClosePage<TableEntity>.OnQueryClosePageAsync))!;
        var close = true;
        await RunAsync(page, page.ClrType, commit: true, method, async (instance, execution) =>
            close = await (Task<bool>)method.Invoke(instance, [record, Context(execution, cancellationToken)])!, cancellationToken);
        return close;
    }

    /// <summary>
    /// A field's "…" button (<c>AssistEdit</c>): calls the method with the on-screen row, which keeps whatever the method
    /// leaves (pending write, as if the user had typed it). Database writes are committed.
    /// </summary>
    public async Task AssistEditAsync(PageMetadata page, PageFieldLayout field, TableEntity record, CancellationToken cancellationToken = default)
    {
        var assist = field.AssistEdit ?? throw new InvalidOperationException($"Field '{field.Property.Name}' has no AssistEdit.");
        var method = assist.Owner.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .First(m => m.Name == assist.Method && m.GetParameters() is [var row, var context] && row.ParameterType.IsInstanceOfType(record) && context.ParameterType == typeof(PageContext));
        await RunAsync(page, assist.Owner, commit: true, method, async (instance, execution) =>
        {
            switch (method.Invoke(instance, [record, Context(execution, cancellationToken)]))
            {
                case Task task: await task; break;
                case ValueTask valueTask: await valueTask; break;
            }
        }, cancellationToken);
    }

    private PageContext Context(Extensibility.ExtensionExecution execution, CancellationToken cancellationToken)
        => new(execution.Data, user, time.GetUtcNow(), Dialogs(execution, cancellationToken), cancellationToken);

    private static IUserDialogs Dialogs(Extensibility.ExtensionExecution execution, CancellationToken cancellationToken)
        => execution.GetService(typeof(IUserDialogs)) as IUserDialogs ?? new NoDialogs();

    /// <summary>No dialog service (should not happen): nobody answers.</summary>
    private sealed class NoDialogs : IUserDialogs
    {
        public bool GuiAllowed => false;
        public Task<bool> ConfirmAsync(string question, bool defaultAnswer = true) => throw NoUserDialogs.Fail(question);
        public Task<int?> StrMenuAsync(IReadOnlyList<string> options, int defaultOption = 0, string? instruction = null) => throw NoUserDialogs.Fail(instruction ?? string.Join(", ", options));
        public Task<TEnum?> StrMenuAsync<TEnum>(string? instruction = null, TEnum? defaultValue = null) where TEnum : struct, Enum => throw NoUserDialogs.Fail(instruction ?? typeof(TEnum).Name);
    }

    private async Task RunAsync(PageMetadata page, Type owner, bool commit, MethodInfo entry, Func<object, Extensibility.ExtensionExecution, Task> body, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
            await using var execution = Extensibility.ExtensionExecution.Begin(scope.Context, services ?? Extensibility.ExtensionExecution.EmptyHost, session?.Current.Services);
            var instance = execution.CreateInstance(owner);
            state.Restore(instance);
            var frame = execution.EnterCode(entry, owner);
            try
            {
                await body(instance, execution);
                frame?.Check();
            }
            catch (TargetInvocationException e) when (e.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e.InnerException);
            }
            finally
            {
                frame?.Dispose();
            }
            state.Capture(instance);
            if (commit) await scope.CompleteAsync(cancellationToken);
            // No CompleteAsync (OnNewRecord): the scope rolls back when disposed.
        }
        catch (Exception ex) when (ex is not PlatformException and not OperationCanceledException && UserErrors.Translate(ex, _logger, $"{page.Caption} · {entry.Name}") is { } translated)
        {
            throw translated;
        }
    }
}
