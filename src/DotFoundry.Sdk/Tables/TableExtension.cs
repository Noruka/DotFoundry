namespace DotFoundry.Tables;

/// <summary>
/// Añade campos a una tabla de otra extensión (o de la misma). La clase
/// hereda de <see cref="TableExtension{TTable}"/> y declara sus propiedades con <see cref="FieldAttribute"/> igual que una
/// tabla. Físicamente es una tabla compañera en el esquema de la extensión que la declara, con el mismo nombre que la
/// tabla extendida y una fila por fila de esta (misma <c>SystemId</c>, borrado en cascada). En el código se accede con
/// <c>row.Extension&lt;TExtension&gt;()</c>; en las páginas se coloca con <see cref="Pages.ExtendsPageAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ExtendsTableAttribute(Type tableType) : Attribute
{
    /// <summary>La tabla que se extiende.</summary>
    public Type TableType { get; } = tableType;

    /// <summary>Nombre físico de la tabla compañera; por defecto el de la tabla extendida.</summary>
    public string? Name { get; init; }
}

/// <summary>
/// Base de los campos añadidos a una tabla (<see cref="ExtendsTableAttribute"/>). Es una <see cref="TableEntity"/>: tiene sus
/// campos de sistema, sus ganchos (<c>OnInsert</c>, <c>OnValidate</c>…) y se consulta con LINQ como cualquier tabla; su
/// <c>SystemId</c> es el de la fila extendida.
/// </summary>
public abstract class TableExtension : TableEntity
{
    /// <summary>
    /// Si la fila compañera existe ya en la base de datos (la cargó el framework) o es nueva (la creó
    /// <see cref="TableEntity.Extension{TExtension}"/>). Lo mantiene el framework; decide entre insertar y actualizar.
    /// </summary>
    public bool IsPersisted { get; set; }
}

/// <summary>Campos añadidos a la tabla <typeparamref name="TTable"/>.</summary>
public abstract class TableExtension<TTable> : TableExtension where TTable : TableEntity
{
}
