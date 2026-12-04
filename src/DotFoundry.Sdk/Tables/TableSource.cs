using DotFoundry.Extensions;

namespace DotFoundry.Tables;

/// <summary>
/// Quién da y guarda las filas de una tabla (15/10/2026), registrado en los servicios con <c>AddTableSource</c> (la
/// plataforma) o en <c>IExtensionStartup.ConfigureServices</c> (una extensión). Es lo que permite que las pantallas de
/// sistema sean páginas normales aunque sus datos no estén en la base de datos del entorno
/// (usuarios, empresas, conjuntos de permisos):
/// <list type="bullet">
/// <item>En una tabla <see cref="TableType.Virtual"/> es obligatorio y lo hace todo: <see cref="ReadAsync"/> devuelve las
/// filas (la plataforma filtra, ordena y pagina en memoria) y los métodos de escritura que sobrescriba deciden qué se puede
/// hacer: sin <see cref="InsertAsync"/> no hay «New», sin <see cref="DeleteAsync"/> no hay «Delete».</item>
/// <item>En una tabla normal es opcional: la lectura sigue siendo de PostgreSQL y las escrituras que sobrescriba sustituyen al
/// guardado de EF Core (crear una empresa ejecuta las instalaciones por empresa; borrarla borra sus datos).</item>
/// </list>
/// Los ganchos sin datos de la entidad (<c>OnInsert</c>, <c>OnModify</c>, <c>OnDelete</c>) corren antes de llamar al origen;
/// los permisos de tabla se comprueban igual que en una tabla normal y <see cref="CanAccess"/> añade la condición propia del
/// origen (solo administradores de la plataforma). Se crea en el ámbito de quien actúa: recibe por constructor sus servicios
/// y su <see cref="ICurrentUser"/>. Un error para el usuario se lanza como <see cref="PlatformException"/>.
/// </summary>
public abstract class TableSource<TEntity> : ITableSource where TEntity : TableEntity
{
    /// <summary>
    /// Las filas que puede ver quien actúa. <paramref name="query"/> trae los filtros de igualdad de la petición (el enlace de
    /// una subpágina, la clave de una ficha) por si el origen quiere leer menos; la plataforma vuelve a aplicar todos los
    /// filtros sobre lo que devuelva, así que devolver de más no es un error.
    /// </summary>
    public virtual Task<IReadOnlyList<TEntity>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => throw new NotSupportedException($"{GetType().Name} does not read rows: only a virtual table's source does.");

    /// <summary>Inserta la fila y devuelve la guardada (con lo que haya calculado el origen: un id, un secreto que se enseña una vez).</summary>
    public virtual Task<TEntity> InsertAsync(TEntity row, CancellationToken cancellationToken) => throw NotSupported(TableOperations.Insert);

    /// <summary>Guarda los cambios de una fila que ya existe y devuelve la guardada.</summary>
    public virtual Task<TEntity> ModifyAsync(TEntity row, CancellationToken cancellationToken) => throw NotSupported(TableOperations.Modify);

    /// <summary>Borra la fila.</summary>
    public virtual Task DeleteAsync(TEntity row, CancellationToken cancellationToken) => throw NotSupported(TableOperations.Delete);

    /// <summary>
    /// Si quien actúa puede usar la tabla, además de sus permisos de tabla. Sin acceso, sus páginas no salen en el buscador
    /// ni se abren. Por defecto, sí.
    /// </summary>
    public virtual bool CanAccess(ICurrentUser user) => true;

    /// <summary>
    /// Qué se puede hacer con la tabla. Por defecto, en una tabla virtual, leer y las escrituras que el origen sobrescribe; en
    /// una tabla normal, todo (lo que el origen no sobrescribe lo hace EF Core). Se sobrescribe para quitar una operación: los
    /// paquetes de extensión no se insertan a mano, se suben con una acción.
    /// </summary>
    public virtual TableOperations Operations => typeof(TEntity).GetCustomAttributes(typeof(TableAttribute), false) is [TableAttribute { Type: TableType.Virtual }]
        ? TableOperations.Read | Implemented
        : TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    /// <summary>Las operaciones que el origen sobrescribe (las que hace él y no EF Core).</summary>
    public TableOperations Implemented => _implemented ??= Detect();

    private TableOperations? _implemented;

    private TableOperations Detect()
    {
        var result = TableOperations.None;
        foreach (var (name, operation) in new[] { (nameof(ReadAsync), TableOperations.Read), (nameof(InsertAsync), TableOperations.Insert), (nameof(ModifyAsync), TableOperations.Modify), (nameof(DeleteAsync), TableOperations.Delete) })
        {
            var method = GetType().GetMethods().First(m => m.Name == name && m.GetBaseDefinition().DeclaringType == typeof(TableSource<TEntity>));
            if (method.DeclaringType != typeof(TableSource<TEntity>))
                result |= operation;
        }
        return result;
    }

    private NotSupportedException NotSupported(TableOperations operation) => new($"{GetType().Name} does not support {operation}.");

    Type ITableSource.EntityType => typeof(TEntity);

    async Task<IReadOnlyList<TableEntity>> ITableSource.ReadAsync(TableSourceQuery query, CancellationToken cancellationToken) => await ReadAsync(query, cancellationToken);

    async Task<TableEntity> ITableSource.InsertAsync(TableEntity row, CancellationToken cancellationToken) => await InsertAsync((TEntity)row, cancellationToken);

    async Task<TableEntity> ITableSource.ModifyAsync(TableEntity row, CancellationToken cancellationToken) => await ModifyAsync((TEntity)row, cancellationToken);

    Task ITableSource.DeleteAsync(TableEntity row, CancellationToken cancellationToken) => DeleteAsync((TEntity)row, cancellationToken);
}

/// <summary>El origen de una tabla sin tipo estático, como lo usa la plataforma.</summary>
public interface ITableSource
{
    Type EntityType { get; }
    TableOperations Operations { get; }
    TableOperations Implemented { get; }
    bool CanAccess(ICurrentUser user);
    Task<IReadOnlyList<TableEntity>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken);
    Task<TableEntity> InsertAsync(TableEntity row, CancellationToken cancellationToken);
    Task<TableEntity> ModifyAsync(TableEntity row, CancellationToken cancellationToken);
    Task DeleteAsync(TableEntity row, CancellationToken cancellationToken);
}

/// <summary>Operaciones de un <see cref="TableSource{TEntity}"/>.</summary>
[Flags]
public enum TableOperations
{
    None = 0,
    Read = 1,
    Insert = 2,
    Modify = 4,
    Delete = 8,
}

/// <summary>
/// Lo que la plataforma sabe de la petición cuando lee de un origen: los valores fijados por igualdad (el enlace de una
/// subpágina, la clave de una ficha, <c>SystemId</c> al buscar una fila), por el nombre de la propiedad.
/// </summary>
public sealed class TableSourceQuery
{
    public static TableSourceQuery All { get; } = new(new Dictionary<string, object?>());

    public TableSourceQuery(IReadOnlyDictionary<string, object?> equalities) => Equalities = equalities;

    public IReadOnlyDictionary<string, object?> Equalities { get; }

    /// <summary>El valor fijado para la propiedad, si la petición la filtra por igualdad.</summary>
    public bool TryGet<T>(string property, out T value)
    {
        if (Equalities.TryGetValue(property, out var raw) && raw is T typed)
        {
            value = typed;
            return true;
        }
        value = default!;
        return false;
    }
}
