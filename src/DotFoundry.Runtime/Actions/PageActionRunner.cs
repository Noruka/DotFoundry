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

/// <summary>Lo que la acción pidió a la UI al terminar bien: notificaciones y páginas que abrir encima.</summary>
public sealed record ActionOutcome(IReadOnlyList<string> Messages, IReadOnlyList<PageOpenRequest> Opens)
{
    /// <summary>La dirección que la acción pidió abrir (<see cref="ActionContext.Hyperlink"/>), o null.</summary>
    public string? Link { get; init; }

    /// <summary>Los textos que la acción pidió mostrar en un diálogo (<see cref="ActionContext.Show"/>).</summary>
    public IReadOnlyList<ActionDialog> Dialogs { get; init; } = [];

    /// <summary>El archivo que la acción pidió descargar (<see cref="ActionContext.Download"/>), o null.</summary>
    public ActionFile? Download { get; init; }
}

/// <summary>Sobre qué filas corre una acción: un filtro (la selección por ids o los filtros de la lista) y cuántas abarca.</summary>
public sealed record ActionTarget(IReadOnlyList<ListFilter> Filters, int Count)
{
    public static readonly ActionTarget None = new([], 0);

    /// <summary>
    /// En un diario, los filtros fijos del lote abierto (y del usuario): la acción recibe todas sus líneas en
    /// <c>ActionContext.Batch</c>, haya o no selección (03/12/2026).
    /// </summary>
    public IReadOnlyList<ListFilter> Batch { get; init; } = [];

    /// <summary>En un diario, la clave del lote abierto (<c>ActionContext.BatchKey</c>).</summary>
    public string? BatchKey { get; init; }

    /// <summary>Una sola fila (la ficha, o la única seleccionada).</summary>
    public static ActionTarget Record(TableMetadata table, Guid systemId) => new([TableService.BySystemId(table, [systemId])], 1);

    /// <summary>Las filas seleccionadas por id.</summary>
    public static ActionTarget Rows(TableMetadata table, IReadOnlyCollection<Guid> systemIds) => new([TableService.BySystemId(table, systemIds)], systemIds.Count);
}

/// <summary>Una acción que el usuario no puede ejecutar; la UI lo muestra como un error de negocio.</summary>
public sealed class ActionNotAllowedException(PageActionMetadata action) : PlatformException(T("You are not allowed to run '{0}'.", action.Caption));

/// <summary>
/// La acción falló después de confirmar una parte (<c>IDataContext.CommitAsync</c>, 03/12/2026): lo confirmado queda, así
/// que la interfaz recarga la página además de mostrar el error.
/// </summary>
public sealed class PartlyCommittedException(string message, Exception inner) : PlatformException(message)
{
    public Exception Cause { get; } = inner;
}

/// <summary>
/// Ejecuta una acción de página: comprueba el permiso, abre un
/// <see cref="UnitOfWorkScope"/>, carga la fila o la selección rastreadas en ese contexto, instancia la clase que declara
/// la acción, llama al método y confirma. Si el método lanza, se revierte y la excepción sigue hasta la UI.
/// </summary>
public sealed class PageActionRunner(IDbContextFactory<PlatformDbContext> factory, ICurrentUser user, IPageActionAuthorizer authorizer, TimeProvider time, IServiceProvider? services = null, Environments.EnvironmentAccessor? session = null, TableService? tables = null, Microsoft.Extensions.Logging.ILogger<PageActionRunner>? logger = null, Pages.PageStateStore? pageState = null)
{
    private readonly Microsoft.Extensions.Logging.ILogger _logger = (Microsoft.Extensions.Logging.ILogger?)logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    /// <summary>Si el usuario actual puede ver y ejecutar la acción (la UI oculta las que no).</summary>
    public ValueTask<bool> IsAllowedAsync(PageMetadata page, PageActionMetadata action, CancellationToken cancellationToken = default)
        => authorizer.IsAllowedAsync(page, action, user, cancellationToken);

    /// <summary>Si la acción tiene con qué ejecutarse: una fila para <see cref="ActionScope.Record"/>, al menos una para <see cref="ActionScope.Selection"/>.</summary>
    public static bool IsEnabled(PageActionMetadata action, ActionTarget target) => action.Scope switch
    {
        ActionScope.Record => target.Count == 1,
        ActionScope.Selection => target.Count >= 1,
        _ => true,
    };

    /// <summary>
    /// Si la acción se muestra (<see cref="PageActionAttribute.Visible"/>) y está habilitada (<see cref="PageActionAttribute.Enabled"/>).
    /// Una condición <c>bool M()</c> no mira la fila y vale sin ella (una variable o un estado de la página); una
    /// <c>bool M(T)</c> se evalúa en memoria sobre la fila ya cargada, y sin fila no restringe nada. Las dos se evalúan
    /// con una instancia de la clase de la acción.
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

    /// <summary>Si la condition deja la acción visible o habilitada; sin condición, siempre. Una que mira la fila sin fila no restringe.</summary>
    private static bool Holds(MethodInfo? condition, object instance, TableEntity? record)
        => condition is null || Evaluate(condition, instance, record) is not false;

    private static bool? Evaluate(MethodInfo condition, object instance, TableEntity? record)
    {
        // Con un parámetro, es la condición sobre la fila: sin fila, no se puede evaluar.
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
    /// Ejecuta la acción. <paramref name="file"/> es el archivo que el usuario eligió para una acción que lo recibe
    /// (<see cref="PageActionMetadata.NeedsFile"/>); sin él, esa acción no se ejecuta. <paramref name="options"/> son las
    /// opciones que rellenó (<see cref="PageActionMetadata.Options"/>); sin ellas, la acción las recibe con sus valores por defecto.
    /// </summary>
    /// <remarks>
    /// Todo error sale como <see cref="PlatformException"/> (03/12/2026): los de negocio tal cual, un conflicto de concurrencia
    /// como <see cref="ConcurrentChangeException"/>, los de PostgreSQL traducidos y los no previstos como
    /// <see cref="UnexpectedErrorException"/> con un id en el registro (<see cref="UserErrors"/>); solo una cancelación sigue igual.
    /// </remarks>
    public async Task<ActionOutcome> RunAsync(PageMetadata page, PageActionMetadata action, ActionTarget target, CancellationToken cancellationToken = default, ActionFile? file = null, TableEntity? options = null)
    {
        // Un uso equivocado del ejecutor (opciones de otra acción) es un error de programación: sale tal cual.
        if (options is not null && (action.Options is null || options.GetType() != action.Options.ClrType))
            throw new ArgumentException($"'{action.Name}' does not receive a {options.GetType().Name}.", nameof(options));
        try
        {
            return await RunCoreAsync(page, action, target, cancellationToken, file, options);
        }
        catch (Exception ex) when (ex is not PlatformException and not PartlyCommittedException && UserErrors.Translate(ex, _logger, $"{page.Caption} · {action.Caption}") is { } translated)
        {
            throw translated;
        }
    }

    private async Task<ActionOutcome> RunCoreAsync(PageMetadata page, PageActionMetadata action, ActionTarget target, CancellationToken cancellationToken, ActionFile? file, TableEntity? options)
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
        // Dentro de una transacción de TableService (un grupo atómico de $batch) la acción se une a ella y no confirma: lo hace
        // quien la abrió. Si no, la acción es su propia transacción.
        var shared = TableService.CurrentTransaction;
        await using var own = shared is null ? await UnitOfWorkScope.BeginAsync(factory, cancellationToken) : null;
        var db = shared ?? own!.Context;
        // La ejecución de código de extensión: resuelve los servicios de la acción y lo que los suscriptores de eventos pidan.
        await using var execution = Extensibility.ExtensionExecution.Begin(db, services ?? Extensibility.ExtensionExecution.EmptyHost, session?.Current.Services);
        try
        {
            return await RunInContextAsync(page, action, target, file, options, db, own, execution, cancellationToken);
        }
        catch (Exception ex) when (db.Committed && ex is not OperationCanceledException)
        {
            var translated = ex as PlatformException ?? UserErrors.Translate(ex, _logger, $"{page.Caption} · {action.Caption}");
            throw new PartlyCommittedException(translated?.Message ?? ex.Message, ex);
        }
    }

    private async Task<ActionOutcome> RunInContextAsync(PageMetadata page, PageActionMetadata action, ActionTarget target, ActionFile? file, TableEntity? options, PlatformDbContext db, UnitOfWorkScope? own, Extensibility.ExtensionExecution execution, CancellationToken cancellationToken)
    {
        var context = await BuildContextAsync(page.Table, action, target, db, cancellationToken);

        var instance = execution.CreateInstance(action.TargetType)
            ?? throw new InvalidOperationException($"'{action.TargetType.FullName}' could not be instantiated.");
        // El estado de la página (03/12/2026): la acción lo ve y lo que cambie se guarda si termina bien.
        pageState?.Restore(instance);
        // Enabled/Visible se comprueban también aquí, sobre la fila recién leída (si la hay): la UI solo apaga el botón.
        if ((action.EnabledWhen ?? action.VisibleWhen) is not null && !IsAvailable(action, instance, RecordOf(context) as TableEntity))
            throw new PlatformException(T("'{0}' is not available for this row.", action.Caption));
        var arguments = action.Parameters.Select((p, i) => p switch { ActionParameter.File => file, ActionParameter.Options => options, _ => Argument(p, action.ParameterTypes[i], context, execution, action.TargetType, cancellationToken) }).ToArray();
        // Los suscriptores de otras extensiones antes de la acción (03/12/2026): pueden rechazarla lanzando o sustituirla con Handled.
        var model = db.Metadata;
        var actionEvent = new Events.PageActionEvent(page.ClrType, action.Name, Events.ActionEvent.OnBefore);
        if (!await RaiseAsync(model.SubscribersOf(page.ClrType, action.Name, Events.ActionEvent.OnBefore), actionEvent, context, execution, cancellationToken))
            await InvokeActionAsync(action, instance, arguments, execution);
        await RaiseAsync(model.SubscribersOf(page.ClrType, action.Name, Events.ActionEvent.OnAfter),
            new Events.PageActionEvent(page.ClrType, action.Name, Events.ActionEvent.OnAfter) { Handled = actionEvent.Handled }, context, execution, cancellationToken);

        if (own is not null) await own.CompleteAsync(cancellationToken);
        else await db.SaveChangesAsync(cancellationToken);
        pageState?.Capture(instance);
        return new ActionOutcome(context.Messages, context.Opens) { Link = context.Link, Dialogs = context.Dialogs, Download = context.DownloadFile };
    }

    /// <summary>Los suscriptores de un momento de la acción, en orden; en <c>OnBefore</c>, el primero que marca <c>Handled</c> corta. Devuelve si quedó resuelta.</summary>
    private static async Task<bool> RaiseAsync(IEnumerable<SubscriberMetadata> subscribers, Events.PageActionEvent actionEvent, ActionContext context, Extensibility.ExtensionExecution execution, CancellationToken cancellationToken)
    {
        foreach (var subscriber in subscribers)
        {
            await Extensibility.EventDispatcher.InvokeAsync(subscriber, execution, RecordOf(context) as TableEntity, actionEvent, null, cancellationToken, SelectedOf(context), context);
            if (actionEvent.When == Events.ActionEvent.OnBefore && actionEvent.Handled) return true;
        }
        return actionEvent.Handled;
    }

    /// <summary>El método de la acción, con los permisos de quien actúa más los indirectos que declara (03/12/2026).</summary>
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

    /// <summary>Unas opciones nuevas, con los valores por defecto que da C# en la clase.</summary>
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
            // Una tabla virtual: las filas las da su origen (sin rastrear; la acción guarda por los servicios que use).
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
            // La fila con sus campos calculados y sus filas de extensión de tabla, rastreadas en la unidad de trabajo.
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
