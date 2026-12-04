using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Extensibility;

/// <summary>
/// Calcula los campos computed de memoria (<c>Value</c>, <c>ValueAsync</c>, <c>Batch</c>; 03/12/2026, punto 2.1 del repaso) de
/// las filas ya leídas, en el orden en que la tabla los define. Corre como código de extensión (<see cref="ExtensionExecution"/>,
/// con los permisos de quien actúa) en la transacción en curso del servicio de tabla o en una unidad de trabajo que nunca se
/// confirma: lo que el código cambie se revierte. En una lista, un campo que falla se queda con su valor por defecto y el
/// error vuelve como aviso; desde el código (<see cref="IDataContext.CalcFieldsAsync{TEntity}(TEntity, System.Linq.Expressions.Expression{Func{TEntity, object}}[])"/>) lanza.
/// </summary>
public sealed class ComputedFieldsRunner(IDbContextFactory<PlatformDbContext> factory, ICurrentUser user, TimeProvider time,
    IServiceProvider? services = null, Environments.EnvironmentAccessor? session = null, ILogger<ComputedFieldsRunner>? log = null)
{
    /// <summary>
    /// Los computed de memoria de <paramref name="table"/> que admite <paramref name="include"/> para <paramref name="rows"/>; devuelve
    /// un aviso por campo que falló (ya registrado en el log).
    /// </summary>
    public async Task<IReadOnlyList<string>> ApplyAsync(TableMetadata table, IReadOnlyList<TableEntity> rows, Func<FieldMetadata, bool>? include = null, CancellationToken cancellationToken = default)
    {
        var fields = table.MemoryComputedFields.Where(f => include is null || include(f)).ToList();
        if (fields.Count == 0 || rows.Count == 0)
            return [];
        List<(FieldMetadata Field, Exception Error)> failures;
        if (fields.All(f => f.Computed!.Kind == ComputedKind.Value))
            failures = ApplyValues(fields, rows);
        else
        {
            var shared = TableService.CurrentTransaction;
            await using var scope = shared is null ? await UnitOfWorkScope.BeginAsync(factory, cancellationToken) : null;
            await using var execution = ExtensionExecution.Begin(shared ?? scope!.Context, services ?? ExtensionExecution.EmptyHost, session?.Current.Services);
            failures = await EvaluateAsync(execution, user, time.GetUtcNow(), table, fields, rows, throwOnError: false, cancellationToken);
            // Sin CompleteAsync: el ámbito propio se revierte al cerrarse.
        }
        foreach (var (field, error) in failures)
            log?.LogWarning(error, "Computed field {Table}.{Field} failed", table.ClrType.Name, field.Property.Name);
        return [.. failures.Select(f => T("'{0}' could not be calculated: {1}", f.Field.Caption, f.Error.Message))];
    }

    /// <summary>
    /// Vuelve a calcular los computed <c>Value</c> de una fila en memoria (la ficha, después de aceptar un campo): no leen datos,
    /// así que siguen al momento a lo que se escribe. Uno que falla se queda con su valor por defecto.
    /// </summary>
    public static void ApplyValues(TableMetadata table, TableEntity entity)
        => ApplyValues([.. table.MemoryComputedFields.Where(f => f.Computed!.Kind == ComputedKind.Value)], [entity]);

    private static List<(FieldMetadata, Exception)> ApplyValues(IReadOnlyList<FieldMetadata> fields, IReadOnlyList<TableEntity> rows)
    {
        var failures = new List<(FieldMetadata, Exception)>();
        foreach (var field in fields)
        {
            Exception? failed = null;
            foreach (var row in rows)
            {
                try { field.SetValue(row, field.Computed!.Value!(row)); }
                catch (Exception e) { failed ??= e; field.SetValue(row, Default(field)); }
            }
            if (failed is not null) failures.Add((field, failed));
        }
        return failures;
    }

    /// <summary>
    /// <see cref="IDataContext.CalcFieldsAsync{TEntity}(IReadOnlyList{TEntity}, System.Linq.Expressions.Expression{Func{TEntity, object}}[])"/>:
    /// en la ejecución en curso sobre el contexto (o una nueva sin servicios de extensión), y lanza si algo falla.
    /// </summary>
    public static async Task EvaluateInAsync(PlatformDbContext context, TableMetadata table, IReadOnlyList<TableEntity> rows, IReadOnlyList<FieldMetadata> fields, CancellationToken cancellationToken)
    {
        var current = ExtensionExecution.Current is { } running && running.Db == context ? running : null;
        await using var owned = current is null ? ExtensionExecution.Begin(context, ExtensionExecution.EmptyHost, null) : null;
        var execution = current ?? owned!;
        var who = execution.Host.GetService(typeof(ICurrentUser)) as ICurrentUser ?? new DevelopmentUser();
        var now = (execution.Host.GetService(typeof(TimeProvider)) as TimeProvider ?? TimeProvider.System).GetUtcNow();
        await EvaluateAsync(execution, who, now, table, fields, rows, throwOnError: true, cancellationToken);
    }

    private static async Task<List<(FieldMetadata Field, Exception Error)>> EvaluateAsync(ExtensionExecution execution, ICurrentUser user, DateTimeOffset now,
        TableMetadata table, IReadOnlyList<FieldMetadata> fields, IReadOnlyList<TableEntity> rows, bool throwOnError, CancellationToken cancellationToken)
    {
        var failures = new List<(FieldMetadata, Exception)>();
        var context = new RecordContext(execution.Data, user, now, cancellationToken);
        // El cálculo es código de la extensión de la tabla: lee con los permisos de quien actúa más los indirectos que declara.
        using var frame = execution.EnterCode(table.ClrType);
        foreach (var field in fields)
        {
            var computed = field.Computed!;
            try
            {
                switch (computed.Kind)
                {
                    case ComputedKind.Value:
                        foreach (var row in rows) field.SetValue(row, computed.Value!(row));
                        break;
                    case ComputedKind.ValueAsync:
                        foreach (var row in rows) field.SetValue(row, await computed.ValueAsync!(row, context));
                        break;
                    case ComputedKind.Batch:
                        var values = await computed.Batch!(rows, context);
                        foreach (var row in rows) field.SetValue(row, values.TryGetValue(row, out var value) ? value : Default(field));
                        break;
                }
            }
            catch (Exception e) when (!throwOnError && e is not OperationCanceledException)
            {
                foreach (var row in rows) field.SetValue(row, Default(field));
                failures.Add((field, e));
            }
        }
        return failures;
    }

    private static object? Default(FieldMetadata field)
        => field.ClrType.IsValueType && Nullable.GetUnderlyingType(field.ClrType) is null ? Activator.CreateInstance(field.ClrType) : null;
}

/// <summary>El enganche de <see cref="PlatformDbContext.ComputedFields"/>: <see cref="ComputedFieldsRunner.EvaluateInAsync"/>.</summary>
public sealed class CodeComputedFields : IComputedFieldsEvaluator
{
    public static readonly CodeComputedFields Instance = new();

    public Task EvaluateAsync(PlatformDbContext context, TableMetadata table, IReadOnlyList<TableEntity> rows, IReadOnlyList<FieldMetadata> fields, CancellationToken cancellationToken)
        => ComputedFieldsRunner.EvaluateInAsync(context, table, rows, fields, cancellationToken);
}
