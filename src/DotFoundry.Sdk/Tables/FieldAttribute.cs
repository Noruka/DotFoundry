namespace DotFoundry.Tables;

/// <summary>
/// Marks a property as a table field. <paramref name="name"/> is the column name in PostgreSQL (snake_case) and its
/// stable identifier (there is no separate id); the property is the human-readable name. The analyzer fills it in from
/// the property name.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class FieldAttribute(string name) : Attribute
{
    /// <summary>Column name in PostgreSQL.</summary>
    public string Name { get; } = name;
}
