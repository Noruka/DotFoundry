namespace DotFoundry.Tables;

/// <summary>
/// What the database does with rows that point to a deleted row, like <c>ON DELETE</c> in PostgreSQL.
/// </summary>
public enum RelationDelete
{
    /// <summary>
    /// The row cannot be deleted while anything references it (the delete fails with a business message).
    /// </summary>
    Restrict,
    /// <summary>The referencing rows are deleted too.</summary>
    Cascade,
    /// <summary>The relation field of the referencing rows is set to null (the field must be nullable).</summary>
    SetNull,
}

/// <summary>
/// Relation between tables: the field stores the key of a row of <paramref name="table"/> (from this extension or one it
/// depends on). The synchronizer creates the foreign key in PostgreSQL, the card offers a dropdown with paged search
/// and the value is checked on save. The field must have the same .NET type as the key it points to (nullable if the
/// relation is optional).
/// <para>
/// A field can carry several relations with <see cref="When"/>: the relation depends on other fields of the row (a
/// participant that is a customer or a vendor depending on its type). The first one whose condition holds applies, in
/// declaration order; one without <see cref="When"/> is the "otherwise" case. With none active, the field accepts any
/// value. A conditional relation has no foreign key: the framework checks it on validate and on save.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = true)]
public sealed class TableRelationAttribute(Type table, string? field = null) : Attribute
{
    /// <summary>Related table (a class that inherits from <see cref="TableEntity"/>).</summary>
    public Type Table { get; } = table;

    /// <summary>
    /// Property of the related table the field points to. Defaults to its primary key; it can also be
    /// <c>SystemId</c>. Must be unique in the related table.
    /// </summary>
    public string? Field { get; } = field;

    /// <summary>
    /// Property of the related table that the dropdown shows next to the key (a name, a description).
    /// </summary>
    public string? DisplayField { get; init; }

    /// <summary>
    /// Whether the key is shown next to <see cref="DisplayField"/> (<c>"C0001 · Acme"</c>). False shows only the display
    /// field, in the dropdown and in read-only values, for keys that are technical identifiers a person never needs to
    /// see (a type name). Needs a <see cref="DisplayField"/>.
    /// </summary>
    public bool ShowKey { get; init; } = true;

    /// <summary>
    /// What happens to these rows when the related row is deleted; by default it cannot be deleted while referenced.
    /// </summary>
    public RelationDelete OnDelete { get; init; } = RelationDelete.Restrict;

    /// <summary>
    /// When this relation applies: comma-separated conditions on fields of this row, in filter syntax
    /// (<c>"Type=Customer"</c>, <c>"Type=Customer|Prospect,Blocked=No"</c>). With several relations on a field, the
    /// first that holds applies. A relation with <c>When</c> has no foreign key and only supports
    /// <see cref="RelationDelete.Restrict"/>.
    /// </summary>
    public string? When { get; init; }

    /// <summary>
    /// Which rows of the related table can be chosen: comma-separated conditions on its fields, in filter syntax
    /// (<c>"Blocked=No"</c>) or with the value of a field of this row (<c>"AccountNo=FIELD(AccountNo)"</c>). The
    /// dropdown offers only those rows and saving another one fails.
    /// </summary>
    public string? Filter { get; init; }
}
