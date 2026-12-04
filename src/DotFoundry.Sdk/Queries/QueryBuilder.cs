using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Queries;

/// <summary>
/// Declares a query: <see cref="From{T}"/> is the first data item and each <c>Join</c> hangs another one off a previous
/// item; columns bind each property of the row to its source. If there is any total (<see cref="Sum{T, TValue}"/>,
/// <see cref="Count(Expression{Func{TRow, int}}, QueryDataItem?)"/>…), the <c>Group</c> columns group.
/// </summary>
public sealed class QueryBuilder<TRow> : IQueryJoiner where TRow : QueryRow
{
    private readonly List<QueryDataItem> _items = [];
    private readonly List<QueryColumnLayout> _columns = [];
    private readonly List<QueryFilterFieldLayout> _filterFields = [];
    private readonly List<QueryFilterLayout> _having = [];
    private readonly List<QueryOrderLayout> _order = [];
    private int? _top;

    internal QueryBuilder() { }

    /// <summary>The first data item: the table each row comes from.</summary>
    public QueryDataItem<T> From<T>() where T : TableEntity
    {
        var item = new QueryDataItem<T>(this, _items.Count, null, QueryJoin.Inner);
        _items.Add(item);
        return item;
    }

    QueryLink<TChild, TParent> IQueryJoiner.Join<TChild, TParent>(QueryDataItem<TParent> parent, QueryJoin join)
    {
        var item = new QueryLink<TChild, TParent>(this, _items.Count, parent, join);
        _items.Add(item);
        return item;
    }

    /// <summary>A column with a field's value; if the query has totals, it groups by it.</summary>
    public QueryBuilder<TRow> Group<T, TValue>(Expression<Func<TRow, TValue>> column, QueryDataItem<T> item, Expression<Func<T, TValue>> source) where T : TableEntity
        => Add(column, QueryColumnMethod.Group, item, Property(source), null);

    /// <summary>A column with the year, month or day of a date (<c>int</c> or <c>int?</c>); groups like <c>Group</c>.</summary>
    public QueryBuilder<TRow> Group<T, TDate>(Expression<Func<TRow, int?>> column, QueryDataItem<T> item, Expression<Func<T, TDate>> date, DatePart part) where T : TableEntity
        => Add(column, QueryColumnMethod.Group, item, Property(date), part);

    /// <summary>The sum of a numeric field.</summary>
    public QueryBuilder<TRow> Sum<T, TValue>(Expression<Func<TRow, TValue>> column, QueryDataItem<T> item, Expression<Func<T, TValue>> source) where T : TableEntity
        => Add(column, QueryColumnMethod.Sum, item, Property(source), null);

    /// <summary>The average of a numeric field.</summary>
    public QueryBuilder<TRow> Average<T, TValue>(Expression<Func<TRow, TValue>> column, QueryDataItem<T> item, Expression<Func<T, TValue>> source) where T : TableEntity
        => Add(column, QueryColumnMethod.Average, item, Property(source), null);

    /// <summary>The smallest value of a field.</summary>
    public QueryBuilder<TRow> Min<T, TValue>(Expression<Func<TRow, TValue>> column, QueryDataItem<T> item, Expression<Func<T, TValue>> source) where T : TableEntity
        => Add(column, QueryColumnMethod.Min, item, Property(source), null);

    /// <summary>The largest value of a field.</summary>
    public QueryBuilder<TRow> Max<T, TValue>(Expression<Func<TRow, TValue>> column, QueryDataItem<T> item, Expression<Func<T, TValue>> source) where T : TableEntity
        => Add(column, QueryColumnMethod.Max, item, Property(source), null);

    /// <summary>
    /// How many rows each group has (<c>int</c> or <c>long</c>); with <paramref name="item"/>, how many have a match in
    /// that data item (what counts in a <see cref="QueryJoin.Left"/> join).
    /// </summary>
    public QueryBuilder<TRow> Count(Expression<Func<TRow, int>> column, QueryDataItem? item = null)
        => Add(column, QueryColumnMethod.Count, item, null, null);

    /// <inheritdoc cref="Count(Expression{Func{TRow, int}}, QueryDataItem?)"/>
    public QueryBuilder<TRow> Count(Expression<Func<TRow, long>> column, QueryDataItem? item = null)
        => Add(column, QueryColumnMethod.Count, item, null, null);

    /// <summary>
    /// A filter field: a nullable property of the row that is not a column. It appears in the filter pane ("Filter totals
    /// by") and filters <paramref name="source"/> before grouping (each customer's sales this year).
    /// </summary>
    public QueryBuilder<TRow> FilterField<T, TValue>(Expression<Func<TRow, TValue>> field, QueryDataItem<T> item, Expression<Func<T, TValue>> source) where T : TableEntity
    {
        _filterFields.Add(new QueryFilterFieldLayout(Row(field), Index(item), Property(source)));
        return this;
    }

    /// <summary>A fixed filter on an already computed column, in filter syntax (<c>"&gt;1000"</c>): applied after grouping.</summary>
    public QueryBuilder<TRow> Where<TValue>(Expression<Func<TRow, TValue>> column, string filter)
    {
        _having.Add(new QueryFilterLayout(Row(column), filter));
        return this;
    }

    /// <summary>The query's order (what the list shows if the user does not sort); several calls, several levels.</summary>
    public QueryBuilder<TRow> OrderBy<TValue>(Expression<Func<TRow, TValue>> column, bool descending = false)
    {
        _order.Add(new QueryOrderLayout(Row(column), descending));
        return this;
    }

    /// <summary>Only the first <paramref name="rows"/> rows in <see cref="OrderBy{TValue}"/> order.</summary>
    public QueryBuilder<TRow> Top(int rows)
    {
        _top = rows;
        return this;
    }

    private QueryBuilder<TRow> Add(LambdaExpression column, QueryColumnMethod method, QueryDataItem? item, PropertyInfo? source, DatePart? part)
    {
        _columns.Add(new QueryColumnLayout(Row(column), method, item is null ? null : Index(item), source, part));
        return this;
    }

    private int Index(QueryDataItem item)
    {
        if (!ReferenceEquals(item.Owner, this))
            throw new ArgumentException("The data item belongs to another query.", nameof(item));
        return item.Index;
    }

    private static PropertyInfo Row(LambdaExpression column) => Member(column, typeof(TRow));

    private static PropertyInfo Property(LambdaExpression source) => Member(source, source.Parameters[0].Type);

    private static PropertyInfo Member(LambdaExpression lambda, Type type)
    {
        var body = lambda.Body is UnaryExpression { NodeType: ExpressionType.Convert } unary ? unary.Operand : lambda.Body;
        if (body is MemberExpression { Member: PropertyInfo property } member && member.Expression == lambda.Parameters[0])
            return property;
        throw new ArgumentException($"'{lambda}' must select a property of {type.Name} (x => x.Field); expressions are not columns.");
    }

    internal QueryLayout ToLayout() => new(
        [.. _items.Select(i => i.ToLayout())], [.. _columns], [.. _filterFields], [.. _having], [.. _order], _top);
}

/// <summary>A data item of a query: a table that is read, with its fixed filters and its join to the previous item.</summary>
public abstract class QueryDataItem
{
    private protected QueryDataItem(object owner, int index, QueryDataItem? parent, QueryJoin join, Type table)
    {
        Owner = owner;
        Index = index;
        Parent = parent;
        JoinKind = join;
        Table = table;
    }

    internal object Owner { get; }
    internal int Index { get; }
    internal QueryDataItem? Parent { get; }
    internal QueryJoin JoinKind { get; }
    internal Type Table { get; }
    private protected List<QueryFilterLayout> Filters { get; } = [];
    private protected List<QueryLinkLayout> Links { get; } = [];

    internal QueryDataItemLayout ToLayout() => new(Index, Table, Parent?.Index, JoinKind, [.. Links], [.. Filters]);
}

/// <inheritdoc cref="QueryDataItem"/>
public class QueryDataItem<T> : QueryDataItem where T : TableEntity
{
    internal QueryDataItem(object owner, int index, QueryDataItem? parent, QueryJoin join) : base(owner, index, parent, join, typeof(T)) { }

    /// <summary>A fixed filter on a field of the table, in filter syntax (<c>"No"</c>, <c>"Open|Pending"</c>, <c>"-CM..CM"</c>).</summary>
    public QueryDataItem<T> Where<TValue>(Expression<Func<T, TValue>> field, string filter)
    {
        Filters.Add(new QueryFilterLayout(QueryExpressionHelper.Property(field), filter));
        return this;
    }

    /// <summary>
    /// Joins another table to this one: <see cref="QueryLink{TChild, TParent}.On{TValue}"/> says through which fields
    /// (except <see cref="QueryJoin.Cross"/>).
    /// </summary>
    public QueryLink<TChild, T> Join<TChild>(QueryJoin join = QueryJoin.Inner) where TChild : TableEntity
        => Owner switch
        {
            IQueryJoiner joiner => joiner.Join<TChild, T>(this, join),
            _ => throw new InvalidOperationException("The data item does not belong to a query."),
        };
}

internal interface IQueryJoiner
{
    QueryLink<TChild, TParent> Join<TChild, TParent>(QueryDataItem<TParent> parent, QueryJoin join) where TChild : TableEntity where TParent : TableEntity;
}

/// <summary>A data item joined to a previous one (<typeparamref name="TParent"/>).</summary>
public sealed class QueryLink<TChild, TParent> : QueryDataItem<TChild> where TChild : TableEntity where TParent : TableEntity
{
    internal QueryLink(object owner, int index, QueryDataItem parent, QueryJoin join) : base(owner, index, parent, join) { }

    /// <summary>A pair of fields that must match (several <c>On</c> calls must all match).</summary>
    public QueryLink<TChild, TParent> On<TValue>(Expression<Func<TChild, TValue>> field, Expression<Func<TParent, TValue>> parentField)
    {
        Links.Add(new QueryLinkLayout(QueryExpressionHelper.Property(field), QueryExpressionHelper.Property(parentField)));
        return this;
    }

    /// <inheritdoc cref="QueryDataItem{T}.Where{TValue}"/>
    public new QueryLink<TChild, TParent> Where<TValue>(Expression<Func<TChild, TValue>> field, string filter)
    {
        base.Where(field, filter);
        return this;
    }
}

/// <summary>What a query declares: what the platform compiles.</summary>
public sealed record QueryLayout(
    IReadOnlyList<QueryDataItemLayout> DataItems,
    IReadOnlyList<QueryColumnLayout> Columns,
    IReadOnlyList<QueryFilterFieldLayout> FilterFields,
    IReadOnlyList<QueryFilterLayout> Having,
    IReadOnlyList<QueryOrderLayout> Order,
    int? Top);

/// <summary>A data item: its table, which item it hangs off and how, the join's field pairs and its fixed filters.</summary>
public sealed record QueryDataItemLayout(int Index, Type Table, int? Parent, QueryJoin Join, IReadOnlyList<QueryLinkLayout> Links, IReadOnlyList<QueryFilterLayout> Filters);

/// <summary>A field pair of a join: the joined item's field and the previous item's field.</summary>
public sealed record QueryLinkLayout(PropertyInfo Field, PropertyInfo ParentField);

/// <summary>A filter in filter syntax on a field.</summary>
public sealed record QueryFilterLayout(PropertyInfo Field, string Filter);

/// <summary>A column: the row property, what it computes, from which data item and field, and the date part.</summary>
public sealed record QueryColumnLayout(PropertyInfo Column, QueryColumnMethod Method, int? DataItem, PropertyInfo? Source, DatePart? Part);

/// <summary>A filter field of the row and the field it filters before grouping.</summary>
public sealed record QueryFilterFieldLayout(PropertyInfo Field, int DataItem, PropertyInfo Source);

/// <summary>One level of the order.</summary>
public sealed record QueryOrderLayout(PropertyInfo Column, bool Descending);
