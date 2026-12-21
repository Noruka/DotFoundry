using System.Collections.Concurrent;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Runtime;

/// <summary>System tools over entities: <c>Validate</c> (and <c>TestField</c> on <see cref="TableEntity"/>).</summary>
public static class EntityTools
{
    private static readonly ConcurrentDictionary<Type, bool> ValidatesWithDataCache = new();

    /// <summary>A new entity for the card, with the defaults C# gives (initializers or constructor).</summary>
    public static TableEntity New(TableMetadata table) => (TableEntity)Activator.CreateInstance(table.ClrType)!;

    /// <summary>
    /// Assigns the value and runs that field's <see cref="TableEntity.OnValidate"/>. If the hook rejects it, the previous value
    /// is restored and the exception reaches the UI to be shown next to the field. No data access: if the table overrides
    /// <see cref="TableEntity.OnValidateAsync"/> and queries, use <see cref="ValidateAsync"/>.
    /// </summary>
    public static void Validate(TableEntity entity, FieldMetadata field, object? value)
        => SyncOverAsync.Run(() => ValidateAsync(entity, field, value, null));

    /// <summary>
    /// <see cref="Validate"/> with the <see cref="IDataContext"/> that <see cref="TableEntity.OnValidateAsync"/> receives; null
    /// gives a context that fails if the hook tries to query.
    /// </summary>
    public static async Task ValidateAsync(TableEntity entity, FieldMetadata field, object? value, IDataContext? data, CancellationToken cancellationToken = default)
    {
        // A field added by a table extension lives in the companion row: that row validates it.
        var owner = Owner(entity, field);
        var previous = field.Property.GetValue(owner);
        field.Property.SetValue(owner, value);
        try
        {
            await owner.OnValidateAsync(field.Property.Name, data ?? NoData.Instance, cancellationToken);
        }
        catch
        {
            field.Property.SetValue(owner, previous);
            throw;
        }
    }

    /// <summary>The row that validates the field: the row itself or, if a table extension adds it, its companion row.</summary>
    public static TableEntity Owner(TableEntity entity, FieldMetadata field)
        => field.IsExtensionField ? entity.Extension(field.Owner.ClrType) : entity;

    /// <summary>Whether the table overrides <see cref="TableEntity.OnValidateAsync"/>; if so, validating needs a unit of work.</summary>
    public static bool ValidatesWithData(Type entityType) => ValidatesWithDataCache.GetOrAdd(entityType, type =>
        type.GetMethod(nameof(TableEntity.OnValidateAsync), [typeof(string), typeof(IDataContext), typeof(CancellationToken)])!.DeclaringType != typeof(TableEntity));

    /// <summary>Data access for a validation without a unit of work: any use is a clear error.</summary>
    private sealed class NoData : IDataContext
    {
        public static readonly NoData Instance = new();

        private static InvalidOperationException Error() => new("This validation runs without data access; call EntityTools.ValidateAsync with an IDataContext.");

        public IQueryable<TEntity> Query<TEntity>() where TEntity : TableEntity => throw Error();
        public Task<TEntity> GetAsync<TEntity>(params object?[] key) where TEntity : TableEntity => throw Error();
        public Task<TEntity?> FindAsync<TEntity>(params object?[] key) where TEntity : TableEntity => throw Error();
        public void Add<TEntity>(TEntity entity) where TEntity : TableEntity => throw Error();
        public void Remove<TEntity>(TEntity entity) where TEntity : TableEntity => throw Error();
        public Task<TSetup> SetupAsync<TSetup>() where TSetup : SetupTable, new() => throw Error();
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => throw Error();
        public Task LoadExtensionsAsync(TableEntity entity, CancellationToken cancellationToken = default) => throw Error();
        public Task<TEntity?> OriginalAsync<TEntity>(TEntity entity, CancellationToken cancellationToken = default) where TEntity : TableEntity => throw Error();
        public Task CommitAsync(CancellationToken cancellationToken = default) => throw Error();
        public void LockTable<TEntity>() where TEntity : TableEntity => throw Error();
        public Task ValidateAsync<TEntity, TValue>(TEntity entity, System.Linq.Expressions.Expression<Func<TEntity, TValue>> field, TValue value, CancellationToken cancellationToken = default) where TEntity : TableEntity => throw Error();
        public Task CalcFieldsAsync<TEntity>(TEntity entity, params System.Linq.Expressions.Expression<Func<TEntity, object?>>[] fields) where TEntity : TableEntity => throw Error();
        public Task CalcFieldsAsync<TEntity>(IReadOnlyList<TEntity> entities, params System.Linq.Expressions.Expression<Func<TEntity, object?>>[] fields) where TEntity : TableEntity => throw Error();
        public Task RenameAsync<TEntity>(TEntity entity, params object?[] newKey) where TEntity : TableEntity => throw Error();
    }
}
