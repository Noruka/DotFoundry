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

/// <summary>Lo que el servicio de tablas necesita saber del origen de una tabla sin crearlo cada vez: qué hace y si quien actúa tiene acceso.</summary>
public sealed record TableSourceInfo(TableOperations Operations, TableOperations Implemented, bool Access);

/// <summary>
/// Los orígenes de tabla (<see cref="TableSource{TEntity}"/>, 15/10/2026) del ámbito de quien actúa. Un origen de la
/// plataforma se registra en los servicios del host con <see cref="TableSourceServiceCollectionExtensions.AddTableSource{TEntity, TSource}"/>;
/// el de una extensión, en su <c>IExtensionStartup</c> (<c>services.AddScoped&lt;TableSource&lt;T&gt;, Origen&gt;()</c>), y se usa
/// dentro de una ejecución de extensión con su propia unidad de trabajo, como un suscriptor. Scoped.
/// </summary>
public sealed class TableSources(IServiceProvider services, IDbContextFactory<PlatformDbContext> factory, ICurrentUser user, Environments.EnvironmentAccessor? session = null)
{
    private readonly Dictionary<Type, TableSourceInfo?> _known = [];

    /// <summary>Qué hace el origen de la tabla y si quien actúa tiene acceso, o null si la tabla no tiene origen.</summary>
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

    /// <summary>Las filas del origen para esos filtros (el origen puede usar los de igualdad para leer menos).</summary>
    public Task<IReadOnlyList<TableEntity>> ReadAsync(TableMetadata table, IReadOnlyList<ListFilter> filters, CancellationToken cancellationToken)
        => UseAsync(table, async source =>
        {
            var rows = await source.ReadAsync(new TableSourceQuery(Equalities(table, filters)), cancellationToken);
            if (table.IsVirtual)
                foreach (var row in rows) row.SystemId = VirtualId(table, row);
            return rows;
        }, cancellationToken);

    /// <summary>
    /// La SystemId de una fila virtual: sale de su clave (la misma clave, la misma SystemId), porque el origen no la guarda y
    /// la UI identifica las filas por ella (la dirección de la ficha, la selección, la línea recién insertada). Una tabla
    /// virtual sin <c>[Key]</c> usa la SystemId que le da su origen.
    /// </summary>
    public static Guid VirtualId(TableMetadata table, TableEntity row)
    {
        // Sin [Key] la clave es la propia SystemId: la pone el origen (el id del usuario, del cliente de la API).
        if (table.BusinessKey.All(f => f.Property.Name == nameof(TableEntity.SystemId)))
            return row.SystemId;
        var key = string.Join('\u001f', table.BusinessKey.Select(f => Convert.ToString(f.GetValue(row), System.Globalization.CultureInfo.InvariantCulture)));
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(table.Name + '\u001e' + key));
        return new Guid(hash.AsSpan(0, 16));
    }

    /// <summary>Inserta, modifica o borra la fila por el origen; devuelve la fila guardada (la misma al borrar).</summary>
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
    /// Un origen cada vez en el ámbito: los de la plataforma comparten servicios con un DbContext por circuito (Identity,
    /// OpenIddict), y el grid pide filas y total a la vez.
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
        // Un origen de extensión: dentro de una ejecución de extensión, con su unidad de trabajo (lo que haga con IDataContext se confirma junto).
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

    /// <summary>Los filtros de igualdad de una petición, por propiedad (los que un origen puede usar para leer menos).</summary>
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

    /// <summary>Las filas como consulta en memoria con el tipo de la tabla, para filtrarlas, ordenarlas y paginarlas con <see cref="TableQuery"/>.</summary>
    public static IQueryable AsQueryable(TableMetadata table, IReadOnlyList<TableEntity> rows)
        => (IQueryable)TypedMethod.MakeGenericMethod(table.ClrType).Invoke(null, [rows])!;

    private static readonly System.Reflection.MethodInfo TypedMethod = typeof(TableSources).GetMethod(nameof(Typed), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

    private static IQueryable<TEntity> Typed<TEntity>(IReadOnlyList<TableEntity> rows) => rows.OfType<TEntity>().ToList().AsQueryable();
}

public static class TableSourceServiceCollectionExtensions
{
    /// <summary>Registra el origen de una tabla de la plataforma (virtual, o normal con escrituras propias), en el ámbito de quien actúa.</summary>
    public static IServiceCollection AddTableSource<TEntity, TSource>(this IServiceCollection services)
        where TEntity : TableEntity where TSource : TableSource<TEntity>
        => services.AddScoped<TableSource<TEntity>, TSource>();
}
