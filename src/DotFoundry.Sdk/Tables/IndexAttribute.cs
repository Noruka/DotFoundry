namespace DotFoundry.Tables;

/// <summary>
/// Secondary key of the table: a PostgreSQL index on those fields (by property name, <c>nameof</c>), in that order. With
/// <see cref="Unique"/> the combination cannot repeat and saving rejects it on the first field with a clear message. In a
/// per-company table the index starts with the company, so uniqueness is within each company. A row with an empty or
/// missing text field does not count for uniqueness: text fields start empty and must not collide with each other.
/// Created by <c>SchemaSynchronizer</c>; removing the declaration removes the index. Errors in <c>DF0110</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class IndexAttribute(params string[] fields) : Attribute
{
    /// <summary>The index fields, by property name.</summary>
    public IReadOnlyList<string> Fields { get; } = fields;

    /// <summary>Whether the combination of values cannot repeat.</summary>
    public bool Unique { get; init; }
}

/// <summary>
/// The field cannot repeat: shorthand for <c>[Index(nameof(Field), Unique = true)]</c>. Within each company in a
/// per-company table, and not counting empty values (see <see cref="IndexAttribute"/>).
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class UniqueAttribute : Attribute;
