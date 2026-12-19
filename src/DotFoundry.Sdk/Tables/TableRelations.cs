using System.Linq.Expressions;
using System.Reflection;

namespace DotFoundry.Tables;

/// <summary>
/// The table declares relations that need conditions or filters: <c>r.Field(x =&gt; x.No).When(x =&gt; x.Type ==
/// LineType.Item).To&lt;Item&gt;().Where((x, i) =&gt; !i.Blocked)</c>. A simple relation can also be declared with
/// <see cref="TableRelationAttribute"/>; one field cannot use both. <typeparamref name="TEntity"/> is the table itself
/// (or the table extension).
/// <para>
/// Several lines on the same field are branches, evaluated in declaration order: the first whose <c>When</c> holds
/// applies, and one without <c>When</c> is the "otherwise" case (only the last one). With no branch active, the field
/// accepts any value.
/// </para>
/// <para>
/// <c>When</c> and <c>Where</c> run in memory and are translated to SQL, so they only use stored fields of the row and
/// of the related table, constants, enum values, comparisons (<c>==</c>, <c>!=</c>, <c>&lt;</c>, <c>&lt;=</c>,
/// <c>&gt;</c>, <c>&gt;=</c>), <c>&amp;&amp;</c>, <c>||</c>, <c>!</c>, yes/no fields, <c>new[] { … }.Contains(field)</c>,
/// <c>StartsWith</c>, <c>EndsWith</c> and <c>Contains</c> on text, and <c>== null</c>.
/// </para>
/// </summary>
public interface ITableRelations<TEntity> where TEntity : TableEntity
{
    static abstract void Relations(RelationBuilder<TEntity> relations);
}

/// <summary>The relations of a table (<see cref="ITableRelations{TEntity}.Relations"/>).</summary>
public sealed class RelationBuilder<TEntity> where TEntity : TableEntity
{
    internal List<RelationDefinition> Definitions { get; } = [];

    /// <summary>The field of this table that stores the related value: <c>x =&gt; x.CustomerNo</c>.</summary>
    public RelationField<TEntity, TValue> Field<TValue>(Expression<Func<TEntity, TValue>> field)
    {
        var definition = new RelationDefinition(RelationExpressions.Property(field, nameof(field)), typeof(TEntity)) { IsBase = _isBase };
        Definitions.Add(definition);
        return new RelationField<TEntity, TValue>(definition);
    }

    /// <summary>
    /// From a table extension: more branches for a field of the extended table <typeparamref name="TBase"/>
    /// (<c>r.Base&lt;SalesLine&gt;().Field(x =&gt; x.No).When(…)</c>), for example for a value an extension adds to an
    /// extensible enum. They are evaluated after the table's own branches, need <c>When</c>, and the field must allow it
    /// (<see cref="RelationTarget{TEntity, TTarget}.Extensible"/>).
    /// </summary>
    public RelationBuilder<TBase> Base<TBase>() where TBase : TableEntity => new(Definitions, isBase: true);

    internal RelationBuilder() { }

    private RelationBuilder(List<RelationDefinition> definitions, bool isBase)
    {
        Definitions = definitions;
        _isBase = isBase;
    }

    private readonly bool _isBase;
}

/// <summary>A relation branch being declared: its condition and its related table.</summary>
public sealed class RelationField<TEntity, TValue> where TEntity : TableEntity
{
    private readonly RelationDefinition _definition;

    internal RelationField(RelationDefinition definition) => _definition = definition;

    /// <summary>When this branch applies, over the fields of the row (<c>x =&gt; x.Type == LineType.Item</c>).</summary>
    public RelationField<TEntity, TValue> When(Expression<Func<TEntity, bool>> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        _definition.When = _definition.When is null ? condition : RelationExpressions.And(_definition.When, condition);
        return this;
    }

    /// <summary>The related table; the field points to its primary key.</summary>
    public RelationTarget<TEntity, TTarget> To<TTarget>() where TTarget : TableEntity
    {
        _definition.Target = typeof(TTarget);
        return new RelationTarget<TEntity, TTarget>(_definition);
    }

    /// <summary>
    /// The related table and the field the value points to: any field, unique or not (<c>i =&gt; i.SearchName</c>). If
    /// it is not unique, saving only checks that some row has that value.
    /// </summary>
    public RelationTarget<TEntity, TTarget> To<TTarget>(Expression<Func<TTarget, TValue>> field) where TTarget : TableEntity
    {
        _definition.Target = typeof(TTarget);
        _definition.TargetField = RelationExpressions.Property(field, nameof(field));
        return new RelationTarget<TEntity, TTarget>(_definition);
    }
}

/// <summary>The rest of a relation branch: which related rows can be chosen and how they are shown.</summary>
public sealed class RelationTarget<TEntity, TTarget> where TEntity : TableEntity where TTarget : TableEntity
{
    private readonly RelationDefinition _definition;

    internal RelationTarget(RelationDefinition definition) => _definition = definition;

    /// <summary>
    /// Which related rows can be chosen, comparing them with fields of the row: <c>(x, c) =&gt; c.AccountNo ==
    /// x.AccountNo &amp;&amp; !c.Blocked</c>. The dropdown offers only those rows and saving another value fails. Several
    /// calls are combined with AND.
    /// </summary>
    public RelationTarget<TEntity, TTarget> Where(Expression<Func<TEntity, TTarget, bool>> filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        _definition.Where = _definition.Where is null ? filter : RelationExpressions.And(_definition.Where, filter);
        return this;
    }

    /// <summary>Which related rows can be chosen, without using the row: <c>c =&gt; !c.Blocked</c>.</summary>
    public RelationTarget<TEntity, TTarget> Where(Expression<Func<TTarget, bool>> filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var row = Expression.Parameter(typeof(TEntity), "x");
        return Where(Expression.Lambda<Func<TEntity, TTarget, bool>>(filter.Body, row, filter.Parameters[0]));
    }

    /// <summary>The field of the related table shown next to the value (a name, a description).</summary>
    public RelationTarget<TEntity, TTarget> Display<TDisplay>(Expression<Func<TTarget, TDisplay>> field)
    {
        _definition.Display = RelationExpressions.Property(field, nameof(field));
        return this;
    }

    /// <summary>
    /// Whether the value is shown next to the display field (<c>"C0001 · Acme"</c>); false shows only the display field,
    /// for technical values a person never needs to see. Needs <see cref="Display"/>.
    /// </summary>
    public RelationTarget<TEntity, TTarget> ShowKey(bool show = true)
    {
        _definition.ShowKey = show;
        return this;
    }

    /// <summary>What happens to these rows when the related row is deleted; by default it cannot be deleted while referenced.</summary>
    public RelationTarget<TEntity, TTarget> OnDelete(RelationDelete onDelete)
    {
        _definition.OnDelete = onDelete;
        return this;
    }

    /// <summary>The dropdown offers the related rows, but the value is not checked and there is no foreign key.</summary>
    public RelationTarget<TEntity, TTarget> LookupOnly()
    {
        _definition.LookupOnly = true;
        return this;
    }

    /// <summary>
    /// Table extensions may add branches to this field (<see cref="RelationBuilder{TEntity}.Base"/>). Set it on any
    /// branch of the field; every branch of the field needs <c>When</c>, or an added one would never apply.
    /// </summary>
    public RelationTarget<TEntity, TTarget> Extensible()
    {
        _definition.Extensible = true;
        return this;
    }
}

/// <summary>An untyped relation branch, as read by the metadata compiler.</summary>
internal sealed class RelationDefinition(PropertyInfo field, Type row)
{
    public PropertyInfo Field { get; } = field;

    /// <summary>The type of the row the expressions receive: the table, or the extended table for a <c>Base</c> branch.</summary>
    public Type Row { get; } = row;

    public bool IsBase { get; init; }
    public LambdaExpression? When { get; set; }
    public Type? Target { get; set; }
    public PropertyInfo? TargetField { get; set; }
    public LambdaExpression? Where { get; set; }
    public PropertyInfo? Display { get; set; }
    public bool ShowKey { get; set; } = true;
    public RelationDelete OnDelete { get; set; } = RelationDelete.Restrict;
    public bool LookupOnly { get; set; }
    public bool Extensible { get; set; }
}

internal static class RelationExpressions
{
    /// <summary>The property of <c>x =&gt; x.Field</c> (a conversion to a nullable type is allowed).</summary>
    public static PropertyInfo Property(LambdaExpression field, string argument)
    {
        ArgumentNullException.ThrowIfNull(field, argument);
        var body = field.Body is UnaryExpression { NodeType: ExpressionType.Convert } convert ? convert.Operand : field.Body;
        if (body is not MemberExpression { Member: PropertyInfo property } member || member.Expression != field.Parameters[0])
            throw new ArgumentException($"Relations are declared with a property of the table: x => x.Field, not '{field}'.", argument);
        return property;
    }

    /// <summary>Both conditions, over the parameters of the first.</summary>
    public static LambdaExpression And(LambdaExpression first, LambdaExpression second)
    {
        var body = second.Body;
        for (var i = 0; i < second.Parameters.Count; i++)
            body = new Replace(second.Parameters[i], first.Parameters[i]).Visit(body);
        return Expression.Lambda(first.Type, Expression.AndAlso(first.Body, body), first.Parameters);
    }

    private sealed class Replace(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }
}
