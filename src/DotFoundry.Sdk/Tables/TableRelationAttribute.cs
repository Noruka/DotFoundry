namespace DotFoundry.Tables;

/// <summary>Qué hace la base de datos con las filas que apuntan a una fila que se borra, como <c>ON DELETE</c> en PostgreSQL.</summary>
public enum RelationDelete
{
    /// <summary>No se puede borrar la fila mientras alguien la referencie (el borrado falla con un mensaje de negocio).</summary>
    Restrict,
    /// <summary>Se borran también las filas que la referencian.</summary>
    Cascade,
    /// <summary>El campo de relación de las filas que la referencian se pone a null (el campo debe admitir null).</summary>
    SetNull,
}

/// <summary>
/// Relación entre tablas: el campo guarda la clave de una fila de
/// <paramref name="table"/> (de esta extensión o de una de la que depende). El sincronizador crea la clave foránea en
/// PostgreSQL, la ficha ofrece un desplegable con búsqueda paginada y el valor se comprueba al guardar.
/// El campo debe tener el mismo tipo .NET que la clave a la que apunta (anulable si la relación es opcional).
/// <para>
/// Un campo puede llevar varias relaciones con <see cref="When"/> (03/12/2026): la relación depende de otros campos de la
/// fila (un participante que es un cliente o un proveedor según su tipo). Vale la primera cuya condición se cumple, en el
/// orden en que se declaran; una sin <see cref="When"/> es la de «si no». Sin ninguna activa, el campo admite cualquier
/// valor. Una relación condicional no tiene clave foránea: la comprueba el framework al validar y al guardar.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = true)]
public sealed class TableRelationAttribute(Type table, string? field = null) : Attribute
{
    /// <summary>Tabla relacionada (una clase que hereda de <see cref="TableEntity"/>).</summary>
    public Type Table { get; } = table;

    /// <summary>
    /// Propiedad de la tabla relacionada a la que apunta el campo. Por defecto su clave primaria; también puede ser
    /// <c>SystemId</c>. Debe ser única en la tabla relacionada.
    /// </summary>
    public string? Field { get; } = field;

    /// <summary>Propiedad de la tabla relacionada que el desplegable muestra junto a la clave (un nombre, una descripción).</summary>
    public string? DisplayField { get; init; }

    /// <summary>Qué pasa con estas filas al borrar la relacionada; por defecto no se puede borrar mientras se la referencie.</summary>
    public RelationDelete OnDelete { get; init; } = RelationDelete.Restrict;

    /// <summary>
    /// Cuándo vale esta relación: condiciones sobre campos de esta fila, separadas por comas, con la sintaxis de filtros
    /// (<c>"Type=Customer"</c>, <c>"Type=Customer|Prospect,Blocked=No"</c>). Con varias relaciones en un campo, vale la
    /// primera que se cumple. Una relación con <c>When</c> no tiene clave foránea y solo admite <see cref="RelationDelete.Restrict"/>.
    /// </summary>
    public string? When { get; init; }

    /// <summary>
    /// Qué filas de la tabla relacionada se pueden elegir: condiciones sobre sus campos, separadas por comas, con la sintaxis
    /// de filtros (<c>"Blocked=No"</c>) o con el valor de un campo de esta fila (<c>"AccountNo=FIELD(AccountNo)"</c>). El
    /// desplegable solo ofrece esas filas y guardar otra falla.
    /// </summary>
    public string? Filter { get; init; }
}
