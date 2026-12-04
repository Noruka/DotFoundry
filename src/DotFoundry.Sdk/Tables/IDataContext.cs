namespace DotFoundry.Tables;

/// <summary>
/// Acceso a datos dentro de una acción, un suscriptor, un job o un gancho de tabla (<see cref="TableEntity.OnInsertAsync"/>…):
/// consultas LINQ sobre cualquier tabla instalada, lectura por clave y altas y bajas. Es la unidad de
/// trabajo de la acción: lo que se cambie en las entidades consultadas se guarda al terminar, sin llamar a nada más. Las
/// consultas ven lo pendiente: antes de ejecutar una, lo añadido o cambiado y aún sin escribir se guarda dentro de la
/// misma transacción, así que no hace falta <see cref="SaveChangesAsync"/> entre un cambio y la consulta que lo cuenta.
/// </summary>
public interface IDataContext
{
    /// <summary>Consulta sobre una tabla; las filas devueltas se rastrean y sus cambios se guardan al terminar la acción.</summary>
    IQueryable<TEntity> Query<TEntity>() where TEntity : TableEntity;

    /// <summary>
    /// Las filas de una consulta (<see cref="Queries.QueryDefinition{TRow}"/>) con filtros puestos antes de leerla: en un campo
    /// de filtro, antes de agrupar (<c>f =&gt; f.Set(r =&gt; r.PostingDateFilter, "-CY..CY")</c>); en una columna, después.
    /// Sin filtros, lo mismo que <see cref="Query{TEntity}()"/>. Las filas no se rastrean: una consulta es de solo lectura.
    /// </summary>
    IQueryable<TRow> Query<TRow>(Action<Queries.QueryFilters<TRow>> filters) where TRow : Queries.QueryRow
        => throw new NotSupportedException("Queries are not available here.");

    /// <summary>
    /// La fila con esa clave primaria (los valores en el orden de los campos <c>[Key]</c>, sin la empresa); si no
    /// existe, <see cref="PlatformException"/> con el texto de siempre («The Plan does not exist.
    /// Identification fields and values: Code='X'»). La fila se rastrea y trae sus extensiones de tabla.
    /// </summary>
    Task<TEntity> GetAsync<TEntity>(params object?[] key) where TEntity : TableEntity;

    /// <summary>Como <see cref="GetAsync{TEntity}"/>, pero devuelve null si la fila no existe.</summary>
    Task<TEntity?> FindAsync<TEntity>(params object?[] key) where TEntity : TableEntity;

    /// <summary>
    /// La fila de una tabla de configuración (<see cref="SetupTable"/>); si aún no existe, se crea con los valores por
    /// defecto de C# y se inserta con la unidad de trabajo.
    /// </summary>
    Task<TSetup> SetupAsync<TSetup>() where TSetup : SetupTable, new();

    /// <summary>Inserta una fila nueva al terminar la acción (pasa por <see cref="TableEntity.OnInsert"/>).</summary>
    void Add<TEntity>(TEntity entity) where TEntity : TableEntity;

    /// <summary>Borra una fila al terminar la acción (pasa por <see cref="TableEntity.OnDelete"/>).</summary>
    void Remove<TEntity>(TEntity entity) where TEntity : TableEntity;

    /// <summary>Escribe lo pendiente sin cerrar la transacción (las consultas ya lo hacen solas; sirve para ver un id generado).</summary>
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// La fila como estaba guardada antes del cambio en curso: en <see cref="TableEntity.OnModifyAsync"/>,
    /// <see cref="TableEntity.OnDeleteAsync"/> y en los suscriptores de antes y después de escribir, lo que había en la base al
    /// empezar el guardado; fuera de un guardado, lo último leído o escrito de esa fila. Null si la fila es nueva o ya no existe.
    /// Es una copia sin rastrear con los campos guardados (sin calculados ni extensiones de tabla): una extensión de tabla
    /// pide la suya con su propia fila (<c>data.OriginalAsync(fila.Extension&lt;X&gt;())</c>).
    /// </summary>
    Task<TEntity?> OriginalAsync<TEntity>(TEntity entity, CancellationToken cancellationToken = default) where TEntity : TableEntity;

    /// <summary>
    /// Carga las filas de extensión de tabla (<see cref="ExtendsTableAttribute"/>) de una fila leída con <see cref="Query{TEntity}()"/>,
    /// para leer o escribir sus campos con <see cref="TableEntity.Extension{TExtension}"/>. La fila actual de una acción ya las trae.
    /// </summary>
    Task LoadExtensionsAsync(TableEntity entity, CancellationToken cancellationToken = default);

    /// <summary>
    /// Guarda lo pendiente, confirma la transacción y abre otra en el mismo contexto (03/12/2026): lo hecho hasta aquí queda
    /// aunque lo que sigue falle. Las filas rastreadas siguen rastreadas y los bloqueos se sueltan (también los de
    /// <see cref="LockTable{TEntity}"/>). Se niega con <see cref="PlatformException"/> dentro de un guardado (los ganchos
    /// <see cref="TableEntity.OnInsertAsync"/>… y los suscriptores de eventos de tabla), de una validación de campo y de la
    /// transacción compartida de una inserción profunda de la API. Un proceso que confirma por lotes debe poder reanudarse.
    /// </summary>
    Task CommitAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Desde aquí y hasta el final de la transacción (o el siguiente <see cref="CommitAsync"/>), toda lectura de la tabla
    /// bloquea las filas que devuelve (<c>SELECT … FOR UPDATE</c>): <see cref="Query{TEntity}()"/>, <see cref="FindAsync{TEntity}"/>
    /// y <see cref="GetAsync{TEntity}"/>, que relee bloqueada la copia rastreada si no tiene cambios.
    /// </summary>
    void LockTable<TEntity>() where TEntity : TableEntity;

    /// <summary>
    /// Valida un campo desde código, por el mismo camino que la ficha: asigna el valor y ejecuta los suscriptores de
    /// <c>OnBeforeValidate</c>, <see cref="TableEntity.OnValidateAsync"/> de la tabla y los de <c>OnAfterValidate</c>. Si
    /// cualquiera lanza, el campo recupera el valor anterior y la excepción sigue. Corre en la transacción de quien llama.
    /// </summary>
    Task ValidateAsync<TEntity, TValue>(TEntity entity, System.Linq.Expressions.Expression<Func<TEntity, TValue>> field, TValue value, CancellationToken cancellationToken = default) where TEntity : TableEntity;

    /// <summary>
    /// Calcula los campos calculados de una fila leída con <see cref="Query{TEntity}()"/>, que llegan sin calcular: sus FlowFields
    /// y sus campos computed (<see cref="ComputedAttribute"/>). Sin campos, todos; con campos, solo esos (<c>x =&gt; x.Balance</c>).
    /// Un calculado cuya tabla origen no puede leer quien actúa se queda sin calcular, como en la lista.
    /// </summary>
    Task CalcFieldsAsync<TEntity>(TEntity entity, params System.Linq.Expressions.Expression<Func<TEntity, object?>>[] fields) where TEntity : TableEntity;

    /// <summary>
    /// Como <see cref="CalcFieldsAsync{TEntity}(TEntity, System.Linq.Expressions.Expression{Func{TEntity, object}}[])"/> para varias
    /// filas: los FlowFields y los computed <c>Sql</c> en una sola consulta y los de memoria con un <c>Batch</c> para todas.
    /// </summary>
    Task CalcFieldsAsync<TEntity>(IReadOnlyList<TEntity> entities, params System.Linq.Expressions.Expression<Func<TEntity, object?>>[] fields) where TEntity : TableEntity;

    /// <summary>
    /// Renombra una fila guardada: cambia su clave (los valores en el orden de los campos <c>[Key]</c>, sin la empresa) y la de
    /// las filas que la referencian, en la transacción de quien llama (03/12/2026). Pasa por <see cref="TableEntity.OnRenameAsync"/>
    /// y los eventos <c>OnBeforeRename</c>/<c>OnAfterRename</c>, no por <see cref="TableEntity.OnModifyAsync"/>. Falla con
    /// <see cref="PlatformException"/> si la tabla no se puede renombrar o si ya existe una fila con la clave nueva.
    /// </summary>
    Task RenameAsync<TEntity>(TEntity entity, params object?[] newKey) where TEntity : TableEntity;
}
