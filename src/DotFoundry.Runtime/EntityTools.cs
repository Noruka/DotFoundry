using System.Collections.Concurrent;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Runtime;

/// <summary>Herramientas de sistema sobre entidades: <c>Validate</c> (y <c>TestField</c> en <see cref="TableEntity"/>).</summary>
public static class EntityTools
{
    private static readonly ConcurrentDictionary<Type, bool> ValidatesWithDataCache = new();

    /// <summary>Entidad nueva para la ficha, con los valores por defecto que da C# (inicializadores o constructor).</summary>
    public static TableEntity New(TableMetadata table) => (TableEntity)Activator.CreateInstance(table.ClrType)!;

    /// <summary>
    /// Asigna el valor y ejecuta <see cref="TableEntity.OnValidate"/> de ese campo. Si el gancho lo
    /// rechaza, el valor anterior se restaura y la excepción llega a la UI para mostrarse junto al campo. Sin acceso a datos:
    /// si la tabla sobrescribe <see cref="TableEntity.OnValidateAsync"/> y consulta, usa <see cref="ValidateAsync"/>.
    /// </summary>
    public static void Validate(TableEntity entity, FieldMetadata field, object? value)
        => ValidateAsync(entity, field, value, null).GetAwaiter().GetResult();

    /// <summary>
    /// <see cref="Validate"/> con el <see cref="IDataContext"/> que recibe <see cref="TableEntity.OnValidateAsync"/>; null, un
    /// contexto que falla si el gancho intenta consultar.
    /// </summary>
    public static async Task ValidateAsync(TableEntity entity, FieldMetadata field, object? value, IDataContext? data, CancellationToken cancellationToken = default)
    {
        // Un campo añadido por una extensión de tabla vive en la fila compañera: la validación la hace ella.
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

    /// <summary>La fila que valida el campo: la propia o, si lo añade una extensión de tabla, su fila compañera.</summary>
    public static TableEntity Owner(TableEntity entity, FieldMetadata field)
        => field.IsExtensionField ? entity.Extension(field.Owner.ClrType) : entity;

    /// <summary>¿Sobrescribe la tabla <see cref="TableEntity.OnValidateAsync"/>? Entonces validar necesita una unidad de trabajo.</summary>
    public static bool ValidatesWithData(Type entityType) => ValidatesWithDataCache.GetOrAdd(entityType, type =>
        type.GetMethod(nameof(TableEntity.OnValidateAsync), [typeof(string), typeof(IDataContext), typeof(CancellationToken)])!.DeclaringType != typeof(TableEntity));

    /// <summary>El acceso a datos de una validación sin unidad de trabajo: cualquier uso es un error claro.</summary>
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
