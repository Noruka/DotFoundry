namespace DotFoundry.Tables;

/// <summary>
/// Adds fields to a table of another extension (or the same one). The class inherits from
/// <see cref="TableExtension{TTable}"/> and declares its properties with <see cref="FieldAttribute"/> like a table.
/// Physically it is a companion table in the declaring extension's schema, with the same name as the extended table and
/// one row per row of it (same <c>SystemId</c>, cascade delete). In code it is accessed with
/// <c>row.Extension&lt;TExtension&gt;()</c>; on pages it is placed with <see cref="Pages.ExtendsPageAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public abstract class ExtendsTableAttribute : Attribute
{
    private protected ExtendsTableAttribute(Type tableType) => TableType = tableType;

    /// <summary>The table being extended.</summary>
    public Type TableType { get; }

    /// <summary>Physical name of the companion table; defaults to the extended table's name.</summary>
    public string? Name { get; init; }
}

/// <summary>Adds fields to the table <typeparamref name="TTable"/>: <c>[ExtendsTable&lt;Customer&gt;]</c>.</summary>
public sealed class ExtendsTableAttribute<TTable> : ExtendsTableAttribute where TTable : TableEntity
{
    public ExtendsTableAttribute() : base(typeof(TTable)) { }
}

/// <summary>
/// Base of the fields added to a table (<see cref="ExtendsTableAttribute"/>). It is a <see cref="TableEntity"/>: it has
/// its own system fields and triggers (<c>OnInsert</c>, <c>OnValidate</c>…) and is queried with LINQ like any table;
/// its <c>SystemId</c> is the extended row's.
/// </summary>
public abstract class TableExtension : TableEntity
{
    /// <summary>
    /// Whether the companion row already exists in the database (loaded by the framework) or is new (created by
    /// <see cref="TableEntity.Extension{TExtension}"/>). Maintained by the framework; decides between insert and update.
    /// </summary>
    public bool IsPersisted { get; set; }

    /// <summary>The row of the extended table this extension row belongs to, once it is attached to one.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    internal TableEntity? Row { get; set; }
}

/// <summary>Fields added to the <typeparamref name="TTable"/> table.</summary>
public abstract class TableExtension<TTable> : TableExtension where TTable : TableEntity
{
    /// <summary>
    /// The row of <typeparamref name="TTable"/> these fields belong to. In the condition of a FlowField declared by the
    /// extension it gives the extended row's fields: <c>(x, t) =&gt; t.AccountNo == x.Base().No</c>.
    /// </summary>
    public TTable Base() => (TTable)(Row ?? throw new InvalidOperationException($"{GetType().Name} is not attached to a {typeof(TTable).Name} row."));
}
