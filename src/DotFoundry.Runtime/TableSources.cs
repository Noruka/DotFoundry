using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime;

/// <summary>What the table service needs to know about a table's source without creating it each time: what it does and whether the caller has access.</summary>
public sealed record TableSourceInfo(TableOperations Operations, TableOperations Implemented, bool Access);

/// <summary>
/// The table sources (<see cref="TableSource{TEntity}"/>) of the caller's scope. A platform source is registered in the
/// host services with <see cref="TableSourceServiceCollectionExtensions.AddTableSource{TEntity, TSource}"/>; an
/// extension's, in its <c>IExtensionStartup</c> (<c>services.AddScoped&lt;TableSource&lt;T&gt;, Source&gt;()</c>), and it
/// is used inside an extension execution with its own unit of work, like a subscriber. Scoped.
/// </summary>
public sealed class TableSources(IServiceProvider services, IDbContextFactory<PlatformDbContext> factory, ICurrentUser user, Environments.EnvironmentAccessor? session = null)
{
    private readonly Dictionary<Type, TableSourceInfo?> _known = [];

    /// <summary>What the table's source does and whether the caller has access, or null if the table has no source.</summary>
    public TableSourceInfo? Find(TableMetadata table)
    {
        if (_known.TryGetValue(table.ClrType, out var known))
            return known;
        TableSourceInfo? info = null;
        if (Platform(table) is { } platform)
            info = Describe(platform);
        else if (Extensions is { } extensions)
        {
            using var context = factory.CreateDbContext();
            var execution = ExtensionExecution.Begin(context, services, extensions);
            try
            {
                if (execution.GetService(SourceType(table)) is ITableSource source)
                    info = Describe(source);
            }
            finally
            {
                execution.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        return _known[table.ClrType] = info;
    }

    /// <summary>The source's rows for those filters (the source can use the equality ones to read less).</summary>
    public Task<IReadOnlyList<TableEntity>> ReadAsync(TableMetadata table, IReadOnlyList<ListFilter> filters, CancellationToken cancellationToken)
        => UseAsync(table, async source =>
        {
            var rows = await source.ReadAsync(new TableSourceQuery(Equalities(table, filters)), cancellationToken);
            if (table.IsVirtual)
                foreach (var row in rows) row.SystemId = VirtualId(table, row);
            return rows;
        }, cancellationToken);

    /// <summary>
    /// The SystemId of a virtual row: derived from its key (same key, same SystemId), because the source does not store it
    /// and the UI identifies rows by it (the card address, the selection, the just-inserted line). A virtual table without
    /// <c>[Key]</c> uses the SystemId its source provides.
    /// </summary>
    public static Guid VirtualId(TableMetadata table, TableEntity row)
    {
        // Without [Key] the key is the SystemId itself, set by the source (the user id, the API client id).
        if (table.BusinessKey.All(f => f.Property.Name == nameof(TableEntity.SystemId)))
            return row.SystemId;
        var key = string.Join('\u001f', table.BusinessKey.Select(f => Convert.ToString(f.GetValue(row), System.Globalization.CultureInfo.InvariantCulture)));
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(table.Name + '\u001e' + key));
        return new Guid(hash.AsSpan(0, 16));
    }

    /// <summary>Inserts, modifies or deletes the row through the source; returns the saved row (the same one on delete).</summary>
    public Task<TableEntity> WriteAsync(TableMetadata table, TableOperations operation, TableEntity row, CancellationToken cancellationToken)
        => UseAsync(table, async source =>
        {
            var saved = operation switch
            {
                TableOperations.Insert => await source.InsertAsync(row, cancellationToken),
                TableOperations.Modify => await source.ModifyAsync(row, cancellationToken),
                TableOperations.Delete => await DeleteAsync(source, row, cancellationToken),
                _ => throw new ArgumentOutOfRangeException(nameof(operation)),
            };
            if (table.IsVirtual) saved.SystemId = VirtualId(table, saved);
            return saved;
        }, cancellationToken);

    private static async Task<TableEntity> DeleteAsync(ITableSource source, TableEntity row, CancellationToken cancellationToken)
    {
        await source.DeleteAsync(row, cancellationToken);
        return row;
    }

    /// <summary>
    /// A new source each time within the scope: platform sources share services that hold one DbContext per circuit
    /// (Identity, OpenIddict), and the grid requests rows and the total at the same time.
    /// </summary>
    private readonly SemaphoreSlim _one = new(1, 1);

    private async Task<TResult> UseAsync<TResult>(TableMetadata table, Func<ITableSource, Task<TResult>> use, CancellationToken cancellationToken)
    {
        if (Find(table) is not { } info)
            throw Missing(table);
        if (!info.Access)
            throw new PermissionDeniedException(T("You do not have access to {0}.", table.Caption));
        await _one.WaitAsync(cancellationToken);
        try
        {
            return await RunAsync(table, use, cancellationToken);
        }
        finally
        {
            _one.Release();
        }
    }

    private async Task<TResult> RunAsync<TResult>(TableMetadata table, Func<ITableSource, Task<TResult>> use, CancellationToken cancellationToken)
    {
        if (Platform(table) is { } platform)
            return await use(platform);
        // An extension source: inside an extension execution with its unit of work (what it does with IDataContext commits together).
        await using var scope = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
        TResult result;
        await using (var execution = ExtensionExecution.Begin(scope.Context, services, Extensions))
        {
            var source = execution.GetService(SourceType(table)) as ITableSource ?? throw Missing(table);
            result = await use(source);
        }
        await scope.CompleteAsync(cancellationToken);
        return result;
    }

    private TableSourceInfo Describe(ITableSource source) => new(source.Operations, source.Implemented, source.CanAccess(user));

    private ITableSource? Platform(TableMetadata table) => services.GetService(SourceType(table)) as ITableSource;

    private ExtensionServiceProvider? Extensions => session?.Current.Services;

    private static Type SourceType(TableMetadata table) => typeof(TableSource<>).MakeGenericType(table.ClrType);

    private static InvalidOperationException Missing(TableMetadata table)
        => new($"The virtual table {table.ClrType.Name} has no TableSource<{table.ClrType.Name}>; register one with AddTableSource (platform) or in an IExtensionStartup (extension).");

    /// <summary>The equality filters of a request, by property (those a source can use to read less).</summary>
    public static IReadOnlyDictionary<string, object?> Equalities(TableMetadata table, IEnumerable<ListFilter> filters)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var filter in filters)
        {
            if (table.FindField(filter.Property) is not { } field)
                continue;
            if (filter.Operator == ListOperator.Equals && filter.Value is not null)
                result[field.Property.Name] = TableQuery.Convert(filter.Value, field.ClrType, field.Enum);
            else if (filter.Operator == ListOperator.In && filter.Value is System.Collections.IEnumerable values and not string && values.Cast<object>().ToList() is [var single])
                result[field.Property.Name] = TableQuery.Convert(single, field.ClrType, field.Enum);
        }
        return result;
    }

    /// <summary>The rows as an in-memory query typed as the table, to filter, sort and page them with <see cref="TableQuery"/>.</summary>
    public static IQueryable AsQueryable(TableMetadata table, IReadOnlyList<TableEntity> rows)
        => (IQueryable)TypedMethod.MakeGenericMethod(table.ClrType).Invoke(null, [rows])!;

    private static readonly System.Reflection.MethodInfo TypedMethod = typeof(TableSources).GetMethod(nameof(Typed), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

    private static IQueryable<TEntity> Typed<TEntity>(IReadOnlyList<TableEntity> rows) => rows.OfType<TEntity>().ToList().AsQueryable();
}

public static class TableSourceServiceCollectionExtensions
{
    /// <summary>Registers the source of a platform table (virtual, or normal with its own writes) in the caller's scope.</summary>
    public static IServiceCollection AddTableSource<TEntity, TSource>(this IServiceCollection services)
        where TEntity : TableEntity where TSource : TableSource<TEntity>
        => services.AddScoped<TableSource<TEntity>, TSource>();
}
