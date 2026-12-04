using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data;
using DotFoundry.Events;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Extensibility;

/// <summary>
/// Publica los eventos a los suscriptores de las extensiones (<see cref="EventSubscriberAttribute"/>): los de tabla los
/// dispara el interceptor de guardado antes y después de escribir, los de integración el código de negocio con
/// <see cref="IEventPublisher"/>, y <see cref="TableEvent.OnAfterValidate"/> la ficha al validar un campo. Todos corren
/// dentro de la unidad de trabajo del publicador, en orden de dependencias de las extensiones; una excepción revierte todo.
/// </summary>
public sealed class EventDispatcher(IServiceProvider host, EnvironmentAccessor session) : IEntityEventDispatcher, IEventPublisher
{
    public Task BeforeSaveAsync(PlatformDbContext context, IReadOnlyList<EntityChange> changes, CancellationToken cancellationToken)
        => DispatchAsync(context, changes, before: true, cancellationToken);

    public async Task AfterSaveAsync(PlatformDbContext context, IReadOnlyList<EntityChange> changes, CancellationToken cancellationToken)
    {
        await DispatchAsync(context, changes, before: false, cancellationToken);
        // Los webhooks de la API: el cambio queda apuntado en la misma transacción, después de los suscriptores.
        if (host.GetService<Api.Webhooks.ApiChangeRecorder>() is { } recorder)
            await recorder.RecordAsync(context, changes, cancellationToken);
    }

    private async Task DispatchAsync(PlatformDbContext context, IReadOnlyList<EntityChange> changes, bool before, CancellationToken cancellationToken)
    {
        var model = context.Metadata;
        if (model.Subscribers.Count == 0) return;
        var work = new List<(SubscriberMetadata Subscriber, TableEntity Entity)>();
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
                work.Add((subscriber, change.Entity));
        }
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
            // El primero que lo da por resuelto corta la cadena (03/12/2026): ningún suscriptor pisa al anterior.
            if (integrationEvent is HandledEvent { Handled: true }) break;
        }
    }

    /// <summary>
    /// Validar un campo desde la ficha, la lista, la API o el código (<see cref="IDataContext.ValidateAsync"/>): asigna el
    /// valor y ejecuta los suscriptores de <see cref="TableEvent.OnBeforeValidate"/>, <see cref="TableEntity.OnValidateAsync"/>
    /// de la tabla y los de <see cref="TableEvent.OnAfterValidate"/> (la fila aún no se guarda); si cualquiera lanza, el campo
    /// recupera su valor. Si la tabla consulta al validar o hay suscriptores, todo corre en una unidad de trabajo corta con su
    /// <see cref="IDataContext"/>; lo que cambien en otras tablas se confirma con ella. Si no, la validación no toca la base.
    /// </summary>
    public async Task ValidateAsync(TableEntity entity, FieldMetadata field, object? value, CancellationToken cancellationToken = default)
    {
        value = await PrepareAsync(host, field, value, cancellationToken);
        // Una relación condicional o con Filter se comprueba al validar, antes de asignar (03/12/2026); la simple, su clave foránea al guardar.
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
        if (before.Count == 0 && after.Count == 0 && !EntityTools.ValidatesWithData(EntityTools.Owner(entity, field).GetType()))
        {
            await EntityTools.ValidateAsync(entity, field, value, null, cancellationToken);
            return;
        }
        // Dentro de una transacción de TableService (la inserción profunda de la API), la validación ve lo que ya se escribió en ella.
        if (TableService.CurrentTransaction is { } shared)
        {
            await using var joined = ExecutionFor(shared);
            await RunValidationAsync(joined.Execution, entity, field, value, before, after, cancellationToken);
            return;
        }
        var factory = host.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        await using var scope = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
        await using var execution = ExtensionExecution.Begin(scope.Context, host, session.Current.Services);
        await RunValidationAsync(execution, entity, field, value, before, after, cancellationToken);
        await scope.CompleteAsync(cancellationToken);
    }

    /// <summary>
    /// Lo que se comprueba antes de asignar: un campo de usuario guarda el código de un usuario que existe, en mayúsculas, y
    /// las propiedades del campo en la tabla (longitud, NotBlank, mínimo y máximo, decimales; 12/11/2026).
    /// </summary>
    internal static async Task<object?> PrepareAsync(IServiceProvider services, FieldMetadata field, object? value, CancellationToken cancellationToken)
    {
        if (field.IsUserCode && value is string { Length: > 0 } code && services.GetService<DotFoundry.Security.IUserDirectory>() is { } directory)
            value = (await directory.FindAsync(code, cancellationToken))?.Code
                ?? throw new FieldValidationException(field.Key, T("'{0}' is not a user.", code));
        return FieldRules.Apply(field, value);
    }

    /// <summary>Si el framework comprueba la relación del campo (condicional o con <c>Filter</c>).</summary>
    internal static bool ChecksRelation(FieldMetadata field) => field.Relations.Any(r => r.IsConditional || r.Filters.Count > 0);

    /// <summary>Falla junto al campo si el valor no vale para la relación que tiene la fila.</summary>
    internal static async Task CheckRelationAsync(PlatformDbContext context, TableEntity entity, FieldMetadata field, object? value, CancellationToken cancellationToken)
    {
        if (await RelationChecks.ProblemAsync(context, field, EntityTools.Owner(entity, field), value, cancellationToken) is { } problem)
            throw new FieldValidationException(field.Key, problem);
    }

    /// <summary>Los eventos <see cref="TableEvent.OnBeforeRename"/> y <see cref="TableEvent.OnAfterRename"/> de una fila que se renombra.</summary>
    public async Task RenameAsync(PlatformDbContext context, TableEntity entity, bool before, CancellationToken cancellationToken)
    {
        var subscribers = context.Metadata.SubscribersOf(entity.GetType(), before ? TableEvent.OnBeforeRename : TableEvent.OnAfterRename).ToList();
        if (subscribers.Count == 0) return;
        await using var execution = ExecutionFor(context);
        foreach (var subscriber in subscribers)
            await InvokeAsync(subscriber, execution.Execution, entity, null, null, cancellationToken);
    }

    /// <summary>Los suscriptores de antes y después de validar ese campo de esa fila.</summary>
    internal static (List<SubscriberMetadata> Before, List<SubscriberMetadata> After) ValidateSubscribers(MetadataModel model, TableEntity entity, FieldMetadata field)
    {
        bool Matches(SubscriberMetadata s) => s.Field is null || s.Field == field.Property.Name || s.Field == field.Key;
        return ([.. model.SubscribersOf(entity.GetType(), TableEvent.OnBeforeValidate).Where(Matches)],
            [.. model.SubscribersOf(entity.GetType(), TableEvent.OnAfterValidate).Where(Matches)]);
    }

    /// <summary>
    /// Asigna el valor y corre, en orden, <see cref="TableEvent.OnBeforeValidate"/>, <see cref="TableEntity.OnValidateAsync"/>
    /// y <see cref="TableEvent.OnAfterValidate"/>; si algo lanza, restaura el valor anterior. Mientras, no se puede confirmar.
    /// </summary>
    internal static async Task RunValidationAsync(ExtensionExecution execution, TableEntity entity, FieldMetadata field, object? value,
        IReadOnlyList<SubscriberMetadata> before, IReadOnlyList<SubscriberMetadata> after, CancellationToken cancellationToken)
    {
        // Un campo añadido por una extensión de tabla vive en la fila compañera: la validación la hace ella.
        var owner = EntityTools.Owner(entity, field);
        var previous = field.Property.GetValue(owner);
        field.Property.SetValue(owner, value);
        execution.Db.ValidatingDepth++;
        try
        {
            foreach (var subscriber in before)
                await InvokeAsync(subscriber, execution, entity, null, field.Property.Name, cancellationToken);
            await owner.OnValidateAsync(field.Property.Name, execution.Data, cancellationToken);
            foreach (var subscriber in after)
                await InvokeAsync(subscriber, execution, entity, null, field.Property.Name, cancellationToken);
        }
        catch
        {
            field.Property.SetValue(owner, previous);
            throw;
        }
        finally
        {
            execution.Db.ValidatingDepth--;
        }
    }

    /// <summary>La ejecución en curso si ya hay una sobre este contexto (una acción que guarda); si no, una nueva sobre el mismo contexto.</summary>
    // Sin async, para que la ejecución abierta aquí sea la actual en quien llama (y en los suscriptores que llama).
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
    /// Llama al suscriptor con cada parámetro resuelto: la fila, el evento, el campo, los datos, el usuario, el token, un
    /// servicio y, en una acción, su selección y su <c>ActionContext</c>.
    /// </summary>
    public static async Task InvokeAsync(SubscriberMetadata subscriber, ExtensionExecution execution, TableEntity? record, object? integrationEvent, string? fieldName, CancellationToken cancellationToken, object? selection = null, object? actionContext = null)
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
        // El suscriptor corre con los permisos de quien actúa más los indirectos que declara (03/12/2026).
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
