using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using DotFoundry.Data;
using DotFoundry.Dialogs;
using DotFoundry.Pages;
using DotFoundry.Events;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Extensibility;

/// <summary>
/// Publishes events to extension subscribers (<see cref="EventSubscriberAttribute"/>): table events are raised by the save
/// interceptor before and after writing, integration events by business code through <see cref="IEventPublisher"/>, and
/// <see cref="TableEvent.OnAfterValidate"/> by the card when a field is validated. All run inside the publisher's unit of
/// work, in extension dependency order; an exception rolls everything back.
/// </summary>
public sealed class EventDispatcher(IServiceProvider host, EnvironmentAccessor session) : IEntityEventDispatcher, IEventPublisher
{
    public Task BeforeSaveAsync(PlatformDbContext context, IReadOnlyList<EntityChange> changes, CancellationToken cancellationToken)
        => DispatchAsync(context, changes, before: true, cancellationToken);

    public async Task AfterSaveAsync(PlatformDbContext context, IReadOnlyList<EntityChange> changes, CancellationToken cancellationToken)
    {
        await DispatchAsync(context, changes, before: false, cancellationToken);
        // API webhooks: the change is recorded in the same transaction, after the subscribers.
        if (host.GetService<Api.Webhooks.ApiChangeRecorder>() is { } recorder)
            await recorder.RecordAsync(context, changes, cancellationToken);
    }

    private Task DispatchAsync(PlatformDbContext context, IReadOnlyList<EntityChange> changes, bool before, CancellationToken cancellationToken)
        => RunAsync(context, Work(context, changes, before, isolated: false), cancellationToken);

    public Task AfterSaveIsolatedAsync(PlatformDbContext context, IReadOnlyList<EntityChange> changes, CancellationToken cancellationToken)
        => RunAsync(context, Work(context, changes, before: false, isolated: true), cancellationToken);

    public bool HasIsolatedSubscribers(PlatformDbContext context, IReadOnlyList<EntityChange> changes)
        => Work(context, changes, before: false, isolated: true).Count > 0;

    /// <summary>The subscribers of each change, in order; the isolated ones of the "after" events run apart, once the save is written.</summary>
    private static List<(SubscriberMetadata Subscriber, TableEntity Entity)> Work(PlatformDbContext context, IReadOnlyList<EntityChange> changes, bool before, bool isolated)
    {
        var model = context.Metadata;
        var work = new List<(SubscriberMetadata Subscriber, TableEntity Entity)>();
        if (model.Subscribers.Count == 0) return work;
        foreach (var change in changes)
        {
            var tableEvent = (change.State, before) switch
            {
                (EntityState.Added, true) => TableEvent.OnBeforeInsert,
                (EntityState.Added, false) => TableEvent.OnAfterInsert,
                (EntityState.Modified, true) => TableEvent.OnBeforeModify,
                (EntityState.Modified, false) => TableEvent.OnAfterModify,
                (EntityState.Deleted, true) => TableEvent.OnBeforeDelete,
                _ => TableEvent.OnAfterDelete,
            };
            foreach (var subscriber in model.SubscribersOf(change.Entity.GetType(), tableEvent))
                if (subscriber.Isolated == isolated)
                    work.Add((subscriber, change.Entity));
        }
        return work;
    }

    private async Task RunAsync(PlatformDbContext context, List<(SubscriberMetadata Subscriber, TableEntity Entity)> work, CancellationToken cancellationToken)
    {
        if (work.Count == 0) return;
        await using var execution = ExecutionFor(context);
        foreach (var (subscriber, entity) in work)
            await InvokeAsync(subscriber, execution.Execution, entity, null, null, cancellationToken);
    }

    public async Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken = default) where TEvent : IIntegrationEvent
    {
        var execution = ExtensionExecution.Required;
        foreach (var subscriber in execution.Db.Metadata.SubscribersOf(integrationEvent.GetType()))
        {
            await InvokeAsync(subscriber, execution, null, integrationEvent, null, cancellationToken);
            // The first subscriber that marks it handled stops the chain: no subscriber overrides the previous one.
            if (integrationEvent is HandledEvent { Handled: true }) break;
        }
    }

    /// <summary>
    /// Validates a field from the card, the list, the API or code (<see cref="IDataContext.ValidateAsync"/>): assigns the
    /// value and runs the <see cref="TableEvent.OnBeforeValidate"/> subscribers, the field's rules (the table's and, when
    /// <paramref name="page"/> is given, the page's), the table's <c>OnChange</c> reactions, the
    /// <see cref="TableEvent.OnAfterValidate"/> subscribers and the page's reactions (the row is not saved yet). If a rule
    /// fails or anything throws, the row gets its previous values back. If something reads data, uses the page, warns or
    /// there are subscribers, everything runs in a short unit of work with its <see cref="IDataContext"/>; changes to other
    /// tables are committed with it. Otherwise validation does not touch the database.
    /// </summary>
    public async Task ValidateAsync(TableEntity entity, FieldMetadata field, object? value, PageMetadata? page = null, CancellationToken cancellationToken = default)
    {
        value = await PrepareAsync(host, field, value, cancellationToken);
        // A conditional relation or one with Filter is checked on validate, before assigning; a simple one by its foreign key on save.
        if (ChecksRelation(field))
        {
            if (TableService.CurrentTransaction is { } transaction)
                await CheckRelationAsync(transaction, entity, field, value, cancellationToken);
            else
            {
                await using var lookup = await host.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken);
                await CheckRelationAsync(lookup, entity, field, value, cancellationToken);
            }
        }
        var model = session.Current.Models.Current;
        var (before, after) = ValidateSubscribers(model, entity, field);
        var validations = EntityTools.ValidationsFor(field);
        var pageValidations = PageValidationsFor(page, field);
        if (before.Count == 0 && after.Count == 0 && pageValidations.Count == 0 && validations.All(v => !v.NeedsData && !v.HasWarnings))
        {
            using var debugged = host.GetService<Debugging.DebugWatch>()?.Begin();
            await EntityTools.ValidateAsync(entity, field, value, null, cancellationToken);
            return;
        }
        // Inside a TableService transaction (the API's deep insert), validation sees what has already been written in it.
        if (TableService.CurrentTransaction is { } shared)
        {
            await using var joined = ExecutionFor(shared);
            await RunValidationAsync(joined.Execution, entity, field, value, before, after, page, cancellationToken);
            return;
        }
        var factory = host.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        await using var scope = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
        await using var execution = ExtensionExecution.Begin(scope.Context, host, session.Current.Services);
        await RunValidationAsync(execution, entity, field, value, before, after, page, cancellationToken);
        await scope.CompleteAsync(cancellationToken);
    }

    private static List<FieldValidation> PageValidationsFor(PageMetadata? page, FieldMetadata field)
        => page is null ? [] : [.. page.Validations.Where(v => v.RunsOn(field))];

    /// <summary>
    /// Checks run before assigning: a user field stores the code of an existing user, in upper case, and the field's
    /// properties on the table (length, NotBlank, minimum and maximum, decimals).
    /// </summary>
    internal static async Task<object?> PrepareAsync(IServiceProvider services, FieldMetadata field, object? value, CancellationToken cancellationToken)
    {
        if (field.IsUserCode && value is string { Length: > 0 } code && services.GetService<DotFoundry.Security.IUserDirectory>() is { } directory)
            value = (await directory.FindAsync(code, cancellationToken))?.Code
                ?? throw new FieldValidationException(field.Key, T("'{0}' is not a user.", code));
        return FieldRules.Apply(field, value);
    }

    /// <summary>Whether the framework checks the field's relation (conditional or with <c>Filter</c>).</summary>
    internal static bool ChecksRelation(FieldMetadata field) => field.Relations.Any(r => r.IsConditional || r.Filters.Count > 0);

    /// <summary>Fails on the field if the value is not valid for the row's relation.</summary>
    internal static async Task CheckRelationAsync(PlatformDbContext context, TableEntity entity, FieldMetadata field, object? value, CancellationToken cancellationToken)
    {
        if (await RelationChecks.ProblemAsync(context, field, EntityTools.Owner(entity, field), value, cancellationToken) is { } problem)
            throw new FieldValidationException(field.Key, problem);
    }

    /// <summary>The <see cref="TableEvent.OnBeforeRename"/> and <see cref="TableEvent.OnAfterRename"/> events of a row being renamed.</summary>
    public async Task RenameAsync(PlatformDbContext context, TableEntity entity, bool before, CancellationToken cancellationToken)
    {
        var subscribers = context.Metadata.SubscribersOf(entity.GetType(), before ? TableEvent.OnBeforeRename : TableEvent.OnAfterRename).ToList();
        if (subscribers.Count == 0) return;
        await using var execution = ExecutionFor(context);
        foreach (var subscriber in subscribers)
            await InvokeAsync(subscriber, execution.Execution, entity, null, null, cancellationToken);
    }

    /// <summary>The before- and after-validate subscribers for that field of that row.</summary>
    internal static (List<SubscriberMetadata> Before, List<SubscriberMetadata> After) ValidateSubscribers(MetadataModel model, TableEntity entity, FieldMetadata field)
    {
        bool Matches(SubscriberMetadata s) => s.Field is null || s.Field == field.Property.Name || s.Field == field.Key;
        return ([.. model.SubscribersOf(entity.GetType(), TableEvent.OnBeforeValidate).Where(Matches)],
            [.. model.SubscribersOf(entity.GetType(), TableEvent.OnAfterValidate).Where(Matches)]);
    }

    /// <summary>
    /// Assigns the value and runs, in order, <see cref="TableEvent.OnBeforeValidate"/>, the rules of the table and of the
    /// page (all of them, reporting every failure together), the table's <c>OnChange</c> reactions,
    /// <see cref="TableEvent.OnAfterValidate"/> and the page's reactions; if anything fails, restores the row's previous
    /// values. Warnings are shown as page notices. Committing is blocked meanwhile.
    /// </summary>
    internal static async Task RunValidationAsync(ExtensionExecution execution, TableEntity entity, FieldMetadata field, object? value,
        IReadOnlyList<SubscriberMetadata> before, IReadOnlyList<SubscriberMetadata> after, PageMetadata? page, CancellationToken cancellationToken)
    {
        var validations = EntityTools.ValidationsFor(field);
        var pageValidations = PageValidationsFor(page, field);
        var snapshot = EntityTools.Snapshot(entity, field);
        field.SetValue(entity, value);
        execution.Db.ValidatingDepth++;
        try
        {
            foreach (var subscriber in before)
                await InvokeAsync(subscriber, execution, entity, null, field.Property.Name, cancellationToken);
            var pageContext = pageValidations.Count > 0 ? PageContextFor(execution, cancellationToken) : null;
            var failures = await FieldValidationRunner.CheckAsync(validations, entity, execution.Data, null, execution.Db, cancellationToken);
            if (pageContext is not null)
                failures.AddRange(await FieldValidationRunner.CheckAsync(pageValidations, entity, execution.Data, pageContext, execution.Db, cancellationToken));
            EntityTools.ThrowOnField(field, failures);
            if (failures.Count > 0 && execution.GetService(typeof(IUserDialogs)) is IUserDialogs dialogs)
                foreach (var warning in failures)
                    dialogs.Notify(new DotFoundry.Notifications.PageNotification(warning.Message) { Record = entity });
            await FieldValidationRunner.ReactAsync(validations, entity, execution.Data, null, execution.Db, cancellationToken);
            foreach (var subscriber in after)
                await InvokeAsync(subscriber, execution, entity, null, field.Property.Name, cancellationToken);
            if (pageContext is not null)
                await FieldValidationRunner.ReactAsync(pageValidations, entity, execution.Data, pageContext, execution.Db, cancellationToken);
        }
        catch
        {
            EntityTools.Restore(entity, snapshot);
            throw;
        }
        finally
        {
            execution.Db.ValidatingDepth--;
        }
    }

    private static PageContext PageContextFor(ExtensionExecution execution, CancellationToken cancellationToken)
    {
        var time = execution.Host.GetService<TimeProvider>() ?? TimeProvider.System;
        var dialogs = execution.GetService(typeof(IUserDialogs)) as IUserDialogs ?? NoUserDialogs.Instance;
        return new PageContext(execution.Data, (ICurrentUser)execution.GetRequiredService(typeof(ICurrentUser)), time.GetUtcNow(), dialogs, cancellationToken);
    }

    /// <summary>The current execution if one already exists on this context (a saving action); otherwise a new one on it.</summary>
    // Not async, so the execution opened here is the current one in the caller (and in the subscribers it calls).
    private OwnedExecution ExecutionFor(PlatformDbContext context)
    {
        if (ExtensionExecution.Current is { } current && current.Db == context)
            return new OwnedExecution(current, owned: false);
        return new OwnedExecution(ExtensionExecution.Begin(context, host, session.Current.Services), owned: true);
    }

    private readonly struct OwnedExecution(ExtensionExecution execution, bool owned) : IAsyncDisposable
    {
        public ExtensionExecution Execution => execution;
        public ValueTask DisposeAsync() => owned ? execution.DisposeAsync() : ValueTask.CompletedTask;
    }

    /// <summary>
    /// Calls the subscriber with each parameter resolved: the row, the event, the field, the data context, the user, the
    /// token, a service and, in an action, its selection and its <c>ActionContext</c>.
    /// </summary>
    public static async Task InvokeAsync(SubscriberMetadata subscriber, ExtensionExecution execution, TableEntity? record, object? integrationEvent, string? fieldName, CancellationToken cancellationToken, object? selection = null, object? actionContext = null)
    {
        var name = $"{subscriber.TargetType.Name}.{subscriber.Method.Name}";
        using var telemetry = Telemetry.TelemetryContext.Enter(execution.Host, execution.Db.Metadata, subscriber.Extension, name);
        if (subscriber.Isolated)
        {
            // Undone and logged if it fails; whoever raised the event goes on.
            var result = await execution.Db.Data.TryRunAsync(() => InvokeCoreAsync(subscriber, execution, record, integrationEvent, fieldName, cancellationToken, selection, actionContext), cancellationToken);
            if (result.Error is { } error)
            {
                (execution.Host.GetService(typeof(ILoggerFactory)) as ILoggerFactory ?? NullLoggerFactory.Instance).CreateLogger<EventDispatcher>()
                    .LogWarning("Isolated subscriber {Subscriber} of {Extension} failed and was undone ({Code}): {Message}",
                        name, subscriber.Extension.Id, ProtectedExecutionErrors.IsolatedSubscriberFailed, error.Message);
                telemetry?.Hub.Emit(new Telemetry.TelemetryEvent(Telemetry.TelemetrySignals.IsolatedSubscriberFailed,
                    $"The isolated subscriber {name} failed and was undone.", DotFoundry.Telemetry.TelemetrySeverity.Warning)
                {
                    Extension = subscriber.Extension,
                    Dimensions = new Dictionary<string, string> { ["subscriber"] = name, ["exceptionType"] = error.GetType().Name, ["codes"] = Telemetry.ExtensionTelemetry.CodesIn(error.Message) },
                    InstanceOnly = new Dictionary<string, string> { ["error.message"] = error.Message },
                });
            }
            return;
        }
        await InvokeCoreAsync(subscriber, execution, record, integrationEvent, fieldName, cancellationToken, selection, actionContext);
    }

    private static async Task InvokeCoreAsync(SubscriberMetadata subscriber, ExtensionExecution execution, TableEntity? record, object? integrationEvent, string? fieldName, CancellationToken cancellationToken, object? selection, object? actionContext)
    {
        var parameters = subscriber.Method.GetParameters();
        var arguments = new object?[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            arguments[i] = subscriber.Parameters[i] switch
            {
                SubscriberParameter.Record => record,
                SubscriberParameter.Event => integrationEvent,
                SubscriberParameter.FieldName => fieldName,
                SubscriberParameter.Data => execution.Data,
                SubscriberParameter.User => execution.GetRequiredService(typeof(ICurrentUser)),
                SubscriberParameter.CancellationToken => cancellationToken,
                SubscriberParameter.Selection => selection,
                SubscriberParameter.ActionContext => actionContext,
                _ => execution.GetRequiredServiceFor(parameters[i].ParameterType, subscriber.TargetType),
            };
        }
        var instance = subscriber.Method.IsStatic ? null : execution.CreateInstance(subscriber.TargetType);
        // The subscriber runs with the acting user's permissions plus the indirect ones it declares.
        var frame = execution.EnterCode(subscriber.Method, subscriber.TargetType);
        try
        {
            object? result;
            try
            {
                result = subscriber.Method.Invoke(instance, arguments);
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
}
