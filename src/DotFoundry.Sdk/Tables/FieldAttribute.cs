namespace DotFoundry.Tables;

/// <summary>
/// Gives a table field a physical column name other than the default. Every public read/write property of a table is a
/// field without any attribute: its column is the property name in snake_case (<c>DailyRate</c> → <c>daily_rate</c>).
/// The column name is the field's stable identifier, so renaming a property without this attribute renames the column,
/// which the platform rejects as a destructive change on install; to rename a property that already has data, keep the
/// old column with <c>[Field("old_name")]</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class FieldAttribute : Attribute
{
    /// <summary>Marks the property as a field with the default column name (the property name in snake_case).</summary>
    public FieldAttribute() { }

    /// <summary>Gives the field the column name <paramref name="name"/> (snake_case).</summary>
    public FieldAttribute(string name) => Name = name;

    /// <summary>Column name in PostgreSQL; <c>null</c> for the default one.</summary>
    public string? Name { get; }
}
