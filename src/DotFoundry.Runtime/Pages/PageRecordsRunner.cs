using System.Reflection;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Pages;

/// <summary>
/// Computes a page's per-row variables: instantiates the page inside an extension execution, passes it the loaded batch
/// (<see cref="IAfterGetRecords{TEntity}"/>) and then each row (<see cref="IAfterGetRecord{TEntity}"/>), and stores the
/// value of its <see cref="PageVariableAttribute"/> properties with each row. Runs in a <see cref="UnitOfWorkScope"/>
/// that is never committed: whatever the code changes in the database is rolled back.
/// </summary>
public sealed class PageRecordsRunner(IDbContextFactory<PlatformDbContext> factory, ICurrentUser user, TimeProvider time, IServiceProvider? services = null, Environments.EnvironmentAccessor? session = null, PageStateStore? state = null)
{
    /// <summary>Attaches the page state to the rows (without computing variables): the saved row of a card.</summary>
    public void StampState(PageMetadata page, IEnumerable<TableEntity?> rows) => state?.Stamp(page, rows);

    public async Task ApplyAsync(PageMetadata page, IReadOnlyList<TableEntity> rows, CancellationToken cancellationToken = default)
    {
        // The page state travels with each row, for conditions by method name.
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

        // Each variable's initial value: every row starts from it, as if the page had just been opened.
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
        // No CompleteAsync: the scope rolls back when disposed.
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
