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
/// Ejecuta los triggers de una página (03/12/2026, punto 3.2 del repaso): <see cref="IOnOpenPage"/>,
/// <see cref="IOnNewRecord{TEntity}"/>, <see cref="IOnQueryClosePage{TEntity}"/> y los <c>AssistEdit</c> de los campos.
/// Cada uno con una instancia nueva de la página (con su estado, <see cref="PageStateStore"/>) dentro de una ejecución de
/// extensión con su propia unidad de trabajo: se confirma salvo en <c>OnNewRecord</c>, que se revierte siempre.
/// </summary>
public sealed class PageTriggerRunner(IDbContextFactory<PlatformDbContext> factory, ICurrentUser user, TimeProvider time, PageStateStore state,
    IServiceProvider? services = null, Environments.EnvironmentAccessor? session = null, ILogger<PageTriggerRunner>? logger = null)
{
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    /// <summary>El estado de las páginas de este circuito.</summary>
    public PageStateStore State => state;

    /// <summary>
    /// Al abrir la página: olvida su estado anterior y, si tiene <see cref="IOnOpenPage"/>, lo ejecuta y devuelve los filtros
    /// que pidió. Si lanza, la página no se abre (el error sale como <see cref="PlatformException"/>).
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
    /// Una fila nueva de la página: <see cref="IOnNewRecord{TEntity}"/> la rellena (lo que escriba en la base se revierte)
    /// y se le deja el estado de la página. <paramref name="previous"/> es la fila de encima en una lista, null en una ficha.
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

    /// <summary>Al salir de la página: false si <see cref="IOnQueryClosePage{TEntity}"/> pide quedarse. Sin trigger, true.</summary>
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
    /// El botón «…» de un campo (<c>AssistEdit</c>): llama al método con la fila de la pantalla, que queda con lo que el
    /// método le deje (pendiente de escribir, como si lo hubiera tecleado el usuario). Lo que escriba en la base se confirma.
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

    /// <summary>Sin servicio de preguntas (no debería pasar): nadie contesta.</summary>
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
            // Sin CompleteAsync (OnNewRecord): el ámbito se revierte al cerrarse.
        }
        catch (Exception ex) when (ex is not PlatformException and not OperationCanceledException && UserErrors.Translate(ex, _logger, $"{page.Caption} · {entry.Name}") is { } translated)
        {
            throw translated;
        }
    }
}
