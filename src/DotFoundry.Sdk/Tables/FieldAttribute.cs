namespace DotFoundry.Tables;

/// <summary>
/// Marca una propiedad como campo de la tabla. <paramref name="name"/> es el nombre de la columna en PostgreSQL (snake_case)
/// y su identificador estable (Shiruka, 10/10/2026: sin id aparte); la propiedad es el nombre humano. El analizador lo rellena
/// desde el nombre de la propiedad.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class FieldAttribute(string name) : Attribute
{
    /// <summary>Nombre de la columna en PostgreSQL.</summary>
    public string Name { get; } = name;
}
