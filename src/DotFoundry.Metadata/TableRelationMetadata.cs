using System.Linq.Expressions;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>
/// A field's relation to a table (<see cref="TableRelationAttribute"/> or a branch of <see cref="ITableRelations{TEntity}"/>),
/// resolved against the model.
/// </summary>
public sealed record TableRelationMetadata(
    TableMetadata Table,
    FieldMetadata Field,
    FieldMetadata? DisplayField,
    RelationDelete OnDelete,
    string ConstraintName)
{
    /// <summary>When it applies: a <c>Func&lt;TRow, bool&gt;</c> over the row holding the field; null means always.</summary>
    public LambdaExpression? When { get; init; }

    /// <summary><see cref="When"/> compiled, for the row being edited.</summary>
    public Func<TableEntity, bool>? WhenTest { get; init; }

    /// <summary>The row's fields <see cref="When"/> reads.</summary>
    public IReadOnlyList<FieldMetadata> WhenFields { get; init; } = [];

    /// <summary>
    /// Which rows of <see cref="Table"/> can be selected: a <c>Func&lt;TRow, TTarget, bool&gt;</c>; null means all. It is
    /// split into <see cref="Filters"/> (simple comparisons) and <see cref="Residual"/> (the rest).
    /// </summary>
    public LambdaExpression? Where { get; init; }

    /// <summary>The parts of <see cref="Where"/> that compare one field of the related table with a constant or a row field.</summary>
    public IReadOnlyList<RelationCondition> Filters { get; init; } = [];

    /// <summary>The parts of <see cref="Where"/> that are not simple comparisons (<c>||</c>, <c>Contains</c>…), or null.</summary>
    public LambdaExpression? Residual { get; init; }

    /// <summary>The row's fields <see cref="Where"/> reads.</summary>
    public IReadOnlyList<FieldMetadata> WhereFields { get; init; } = [];

    /// <summary>
    /// The row fields that, with <see cref="Field"/>, form the related table's key (<c>(x, v) =&gt; v.ItemNo == x.No</c>
    /// for a key <c>(ItemNo, Code)</c>): the foreign key includes them, in the order of the key.
    /// </summary>
    public IReadOnlyList<(FieldMetadata Row, FieldMetadata Target)> KeyFields { get; init; } = [];

    /// <summary>
    /// Whether the key is shown next to the display field; false only when there is a display field.
    /// </summary>
    public bool ShowKey { get; init; } = true;

    /// <summary>Whether the relation is one of several or has <c>When</c>: it has no foreign key and the framework checks it.</summary>
    public bool IsConditional { get; init; }

    /// <summary>The value is offered in the dropdown but not checked (<c>LookupOnly()</c>).</summary>
    public bool LookupOnly { get; init; }

    /// <summary>
    /// Whether one row at most has the value: the target is the primary key, <c>SystemId</c>, or the rest of the key comes
    /// from <see cref="KeyFields"/>.
    /// </summary>
    public bool IsUnique { get; init; }

    /// <summary>Whether it is a PostgreSQL foreign key: a simple, checked relation to a unique target of a stored table.</summary>
    public bool HasForeignKey => !IsConditional && !LookupOnly && IsUnique && Table.IsStored;

    /// <summary>Whether the framework checks the value on save: no foreign key, or a <c>Where</c> beyond the key.</summary>
    public bool IsChecked => !LookupOnly && !Table.IsVirtual
        && (!HasForeignKey || Residual is not null || Filters.Count > KeyFields.Count);

    /// <summary>
    /// Whether the framework blocks deleting a referenced row: there is no foreign key doing it and <see cref="OnDelete"/>
    /// is not <see cref="RelationDelete.None"/>.
    /// </summary>
    public bool ChecksDelete => !LookupOnly && !Table.IsVirtual && !HasForeignKey && OnDelete != RelationDelete.None;
}

/// <summary>
/// A simple part of a relation's <c>Where</c>: the related table's <see cref="Field"/> compared (<see cref="Operator"/>:
/// <c>Equal</c>, <c>NotEqual</c>, <c>LessThan</c>…) with the constant <see cref="Value"/> or with the row's field
/// <see cref="From"/>.
/// </summary>
public sealed record RelationCondition(FieldMetadata Field, ExpressionType Operator, object? Value, FieldMetadata? From)
{
    public override string ToString()
    {
        var symbol = Operator switch
        {
            ExpressionType.Equal => "=", ExpressionType.NotEqual => "<>", ExpressionType.LessThan => "<",
            ExpressionType.LessThanOrEqual => "<=", ExpressionType.GreaterThan => ">", _ => ">=",
        };
        return From is null ? $"{Field.Property.Name}{symbol}{Value ?? "''"}" : $"{Field.Property.Name}{symbol}FIELD({From.Property.Name})";
    }
}

/// <summary>A field of <see cref="Source"/> with a relation without foreign key to the table that holds this reference.</summary>
public sealed record RelationReference(TableMetadata Source, FieldMetadata Field, TableRelationMetadata Relation);
