using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Extensibility;

/// <summary>
/// <see cref="IDataContext.ValidateAsync"/> (03/12/2026): el mismo camino que la ficha (<see cref="EventDispatcher.ValidateAsync"/>),
/// pero en la transacción de quien llama y con su ejecución de extensión; sin ella (un contexto suelto), una nueva sobre el contexto.
/// </summary>
public sealed class CodeFieldValidation : IFieldValidation
{
    public static readonly CodeFieldValidation Instance = new();

    public async Task ValidateAsync(PlatformDbContext context, TableEntity entity, FieldMetadata field, object? value, CancellationToken cancellationToken)
    {
        var current = ExtensionExecution.Current is { } running && running.Db == context ? running : null;
        await using var owned = current is null ? ExtensionExecution.Begin(context, ExtensionExecution.EmptyHost, null) : null;
        var execution = current ?? owned!;
        value = await EventDispatcher.PrepareAsync(execution.Host, field, value, cancellationToken);
        if (EventDispatcher.ChecksRelation(field))
            await EventDispatcher.CheckRelationAsync(context, entity, field, value, cancellationToken);
        var (before, after) = EventDispatcher.ValidateSubscribers(context.Metadata, entity, field);
        await EventDispatcher.RunValidationAsync(execution, entity, field, value, before, after, cancellationToken);
    }
}
