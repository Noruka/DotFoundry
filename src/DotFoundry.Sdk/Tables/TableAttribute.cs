namespace DotFoundry.Tables;

/// <summary>
/// Marca una clase como tabla de la plataforma. <paramref name="name"/> es el nombre físico de la tabla en PostgreSQL
/// (snake_case) y su identificador estable (Shiruka, 10/10/2026: sin id aparte): la clase es el nombre humano y se
/// renombra libremente; cambiar el nombre físico es un cambio destructivo que pasa por <see cref="ObsoletedAttribute"/> y
/// un paso de actualización. El analizador lo rellena desde el nombre de la clase; solo se escribe a mano para otro nombre.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class TableAttribute(string name) : Attribute
{
    /// <summary>Nombre físico de la tabla en PostgreSQL.</summary>
    public string Name { get; } = name;

    /// <summary>
    /// Datos por empresa. Con <c>true</c> (por defecto) cada empresa del entorno ve solo sus
    /// filas: el framework añade la columna de sistema <c>company_name</c>, la pone en la clave primaria y filtra toda
    /// consulta por la empresa actual. Con <c>false</c> la tabla es común a todas las empresas del entorno (una tabla de
    /// configuración de la plataforma, la propia lista de empresas).
    /// </summary>
    public bool DataPerCompany { get; init; } = true;

    /// <summary>
    /// Dónde viven las filas (15/10/2026). <see cref="TableType.Normal"/> (por
    /// defecto) es una tabla de PostgreSQL. <see cref="TableType.Virtual"/> no tiene tabla en la base de datos del entorno:
    /// sus filas las da y las guarda un <see cref="TableSource{TEntity}"/> registrado en los servicios (los usuarios de la
    /// plataforma, los entornos del plano de control, los trabajos de Hangfire, una API externa) y sus páginas son páginas
    /// normales. Una tabla virtual es común a todas las empresas.
    /// </summary>
    public TableType Type { get; init; }

    /// <summary>
    /// Si «Copy company» copia las filas de la tabla a la empresa nueva (20/11/2026). Por defecto sí;
    /// <c>false</c> deja la tabla vacía en la copia (registros de log, colas, bandejas de usuario). Solo tiene sentido
    /// en una tabla por empresa (<c>DF0258</c>).
    /// </summary>
    public bool CopyWithCompany { get; init; } = true;

    /// <summary>
    /// La lista que abre pulsar un campo calculado que suma, cuenta o lee esta tabla (drill-down, 03/12/2026), filtrada por
    /// los filtros del cálculo. Sin ella, la primera lista de la tabla. Tiene que ser una <c>ListPage</c> de esta tabla (<c>DF0141</c>).
    /// </summary>
    public Type? DrillDownPage { get; init; }

    /// <summary>
    /// La lista del diálogo «Select from full list» de un campo que se relaciona con esta tabla (03/12/2026). Sin ella,
    /// <see cref="DrillDownPage"/>, y sin las dos, la primera lista de la tabla. Tiene que ser una <c>ListPage</c> de esta tabla (<c>DF0142</c>).
    /// </summary>
    public Type? LookupPage { get; init; }

    private bool? _allowRename;

    /// <summary>
    /// Si se puede cambiar la clave de una fila ya guardada (renombrar, 03/12/2026). Por defecto sí: la ficha deja editar la
    /// clave y las filas que la referencian cambian con ella. Una tabla virtual, una de configuración o una con clave
    /// autoincremental no se renombran nunca (<c>DF0184</c> si se pide).
    /// </summary>
    public bool AllowRename { get => _allowRename ?? true; init => _allowRename = value; }

    /// <summary>Si <see cref="AllowRename"/> se escribió en el atributo (para avisar de un <c>true</c> que no puede cumplirse).</summary>
    internal bool AllowRenameDeclared => _allowRename.HasValue;
}

/// <summary>Dónde viven las filas de una tabla.</summary>
public enum TableType
{
    /// <summary>Una tabla de PostgreSQL en la base de datos del entorno.</summary>
    Normal,
    /// <summary>Sin tabla: las filas las da un <see cref="TableSource{TEntity}"/>.</summary>
    Virtual,
}
