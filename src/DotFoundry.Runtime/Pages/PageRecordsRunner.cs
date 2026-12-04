using System.Reflection;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Pages;

/// <summary>
/// Calcula las variables de una página por fila: instancia la página dentro de una
/// ejecución de extensión, le pasa el tramo cargado (<see cref="IAfterGetRecords{TEntity}"/>) y después cada fila
/// (<see cref="IAfterGetRecord{TEntity}"/>), y guarda junto a cada fila el valor de sus <see cref="PageVariableAttribute"/>.
/// Corre en un <see cref="UnitOfWorkScope"/> que nunca se confirma: lo que el código cambie en la base de datos se revierte.
/// </summary>
public sealed class PageRecordsRunner(IDbContextFactory<PlatformDbContext> factory, ICurrentUser user, TimeProvider time, IServiceProvider? services = null, Environments.EnvironmentAccessor? session = null, PageStateStore? state = null)
{
    /// <summary>Deja el estado de la página junto a las filas (sin calcular variables): la fila guardada de una ficha.</summary>
    public void StampState(PageMetadata page, IEnumerable<TableEntity?> rows) => state?.Stamp(page, rows);

    public async Task ApplyAsync(PageMetadata page, IReadOnlyList<TableEntity> rows, CancellationToken cancellationToken = default)
    {
        // El estado de la página va con cada fila, para las condiciones por nombre de método (03/12/2026).
        state?.Stamp(page, rows);
        if (!page.HandlesRecords || rows.Count == 0)
            return;
        await using var scope = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
        await using var execution = Extensibility.ExtensionExecution.Begin(scope.Context, services ?? Extensibility.ExtensionExecution.EmptyHost, session?.Current.Services);
        var instance = execution.CreateInstance(page.ClrType)
            ?? throw new InvalidOperationException($"'{page.ClrType.FullName}' could not be instantiated.");
        state?.Restore(instance);
        var context = new RecordContext(execution.Data, user, time.GetUtcNow(), cancellationToken);
        var entity = page.Table.ClrType;

        // El valor inicial de cada variable: cada fila empieza desde él, como si la página se acabara de abrir.
        var initial = page.Variables.Select(v => (v.Property, Value: v.Property.GetValue(instance))).ToList();

        if (typeof(IAfterGetRecords<>).MakeGenericType(entity) is var batch && batch.IsInstanceOfType(instance))
        {
            var typed = Array.CreateInstance(entity, rows.Count);
            for (var i = 0; i < rows.Count; i++) typed.SetValue(rows[i], i);
            await Invoke(batch.GetMethod(nameof(IAfterGetRecords<TableEntity>.OnAfterGetRecordsAsync))!, instance, [typed, context]);
        }
        var single = typeof(IAfterGetRecord<>).MakeGenericType(entity);
        var perRow = single.IsInstanceOfType(instance) ? single.GetMethod(nameof(IAfterGetRecord<TableEntity>.OnAfterGetRecordAsync)) : null;
        foreach (var row in rows)
        {
            foreach (var (property, value) in initial) property.SetValue(instance, value);
            if (perRow is not null)
                await Invoke(perRow, instance, [row, context]);
            foreach (var variable in page.Variables)
                row.SetPageVariable(variable.Property.Name, variable.Property.GetValue(instance));
        }
        // Sin CompleteAsync: el ámbito se revierte al cerrarse.
    }

    private static async Task Invoke(MethodInfo method, object instance, object[] arguments)
    {
        try
        {
            if (method.Invoke(instance, arguments) is Task task) await task;
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e.InnerException);
        }
    }
}
