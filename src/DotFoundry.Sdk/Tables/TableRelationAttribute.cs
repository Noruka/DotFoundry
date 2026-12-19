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
    /// <summary>
    /// Nothing is checked on delete: the referencing rows keep their value. Only for relations without a foreign key
    /// (conditional, or to a field that is not unique).
    /// </summary>
    None,
}

/// <summary>
/// Relation between tables: the field stores a value of a field of another table (from this extension or one it depends
/// on), by default its primary key: <c>[TableRelation&lt;Customer&gt;]</c>. The card offers a dropdown with paged search and the value is checked on
/// save. The field must have the same .NET type as the field it points to (nullable if the relation is optional).
/// <para>
/// When the target is the primary key (or <c>SystemId</c>), the synchronizer creates a foreign key in PostgreSQL. Any
/// other field can be the target too, unique or not: then the framework checks on save that some row has that value.
/// Relations with conditions or filters are declared with <see cref="ITableRelations{TEntity}"/>.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
public abstract class TableRelationAttribute : Attribute
{
    private protected TableRelationAttribute(Type table, string? field)
    {
        Table = table;
        Field = field;
    }

    /// <summary>Related table (a class that inherits from <see cref="TableEntity"/>).</summary>
    public Type Table { get; }

    /// <summary>
    /// Property of the related table the field points to. Defaults to its primary key; it can be any stored field
    /// (<c>nameof(Item.SearchName)</c>), unique or not.
    /// </summary>
    public string? Field { get; }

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
}

/// <summary>
/// Relation to <typeparamref name="TTable"/>: to its primary key, or to <paramref name="field"/>
/// (<c>[TableRelation&lt;Item&gt;(nameof(Item.SearchName))]</c>).
/// </summary>
public sealed class TableRelationAttribute<TTable>(string? field = null) : TableRelationAttribute(typeof(TTable), field)
    where TTable : TableEntity;
