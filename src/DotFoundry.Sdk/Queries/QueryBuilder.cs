using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Queries;

/// <summary>
/// Declara una consulta (03/12/2026): <see cref="From{T}"/> es el primer elemento de datos y cada <c>Join</c> cuelga otro de uno
/// anterior; las columnas enlazan cada propiedad de la fila con su origen. Si hay algún total (<see cref="Sum{T, TValue}"/>,
/// <see cref="Count(Expression{Func{TRow, int}}, QueryDataItem?)"/>…), las columnas de <c>Group</c> agrupan.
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

    /// <summary>El primer elemento de datos: la tabla de la que sale cada fila.</summary>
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

    /// <summary>Una columna con el valor de un campo; si la consulta tiene totales, agrupa por ella.</summary>
    public QueryBuilder<TRow> Group<T, TValue>(Expression<Func<TRow, TValue>> column, QueryDataItem<T> item, Expression<Func<T, TValue>> source) where T : TableEntity
        => Add(column, QueryColumnMethod.Group, item, Property(source), null);

    /// <summary>Una columna con el año, el mes o el día de una fecha (<c>int</c> o <c>int?</c>); agrupa como <c>Group</c>.</summary>
    public QueryBuilder<TRow> Group<T, TDate>(Expression<Func<TRow, int?>> column, QueryDataItem<T> item, Expression<Func<T, TDate>> date, DatePart part) where T : TableEntity
        => Add(column, QueryColumnMethod.Group, item, Property(date), part);

    /// <summary>La suma de un campo numérico.</summary>
    public QueryBuilder<TRow> Sum<T, TValue>(Expression<Func<TRow, TValue>> column, QueryDataItem<T> item, Expression<Func<T, TValue>> source) where T : TableEntity
        => Add(column, QueryColumnMethod.Sum, item, Property(source), null);

    /// <summary>La media de un campo numérico.</summary>
    public QueryBuilder<TRow> Average<T, TValue>(Expression<Func<TRow, TValue>> column, QueryDataItem<T> item, Expression<Func<T, TValue>> source) where T : TableEntity
        => Add(column, QueryColumnMethod.Average, item, Property(source), null);

    /// <summary>El menor valor de un campo.</summary>
    public QueryBuilder<TRow> Min<T, TValue>(Expression<Func<TRow, TValue>> column, QueryDataItem<T> item, Expression<Func<T, TValue>> source) where T : TableEntity
        => Add(column, QueryColumnMethod.Min, item, Property(source), null);

    /// <summary>El mayor valor de un campo.</summary>
    public QueryBuilder<TRow> Max<T, TValue>(Expression<Func<TRow, TValue>> column, QueryDataItem<T> item, Expression<Func<T, TValue>> source) where T : TableEntity
        => Add(column, QueryColumnMethod.Max, item, Property(source), null);

    /// <summary>
    /// Cuántas filas hay en cada grupo (<c>int</c> o <c>long</c>); con <paramref name="item"/>, cuántas tienen pareja en ese
    /// elemento de datos (lo que cuenta en una unión <see cref="QueryJoin.Left"/>).
    /// </summary>
    public QueryBuilder<TRow> Count(Expression<Func<TRow, int>> column, QueryDataItem? item = null)
        => Add(column, QueryColumnMethod.Count, item, null, null);

    /// <inheritdoc cref="Count(Expression{Func{TRow, int}}, QueryDataItem?)"/>
    public QueryBuilder<TRow> Count(Expression<Func<TRow, long>> column, QueryDataItem? item = null)
        => Add(column, QueryColumnMethod.Count, item, null, null);

    /// <summary>
    /// Un campo de filtro: una propiedad anulable de la fila que no es columna. Sale en el panel de filtros («Filter totals by»)
    /// y filtra <paramref name="source"/> antes de agrupar (la venta de este año de cada cliente).
    /// </summary>
    public QueryBuilder<TRow> FilterField<T, TValue>(Expression<Func<TRow, TValue>> field, QueryDataItem<T> item, Expression<Func<T, TValue>> source) where T : TableEntity
    {
        _filterFields.Add(new QueryFilterFieldLayout(Row(field), Index(item), Property(source)));
        return this;
    }

    /// <summary>Un filtro fijo sobre una columna ya calculada, con la sintaxis de filtros (<c>"&gt;1000"</c>): después de agrupar.</summary>
    public QueryBuilder<TRow> Where<TValue>(Expression<Func<TRow, TValue>> column, string filter)
    {
        _having.Add(new QueryFilterLayout(Row(column), filter));
        return this;
    }

    /// <summary>El orden de la consulta (lo que la lista muestra si el usuario no ordena); varias llamadas, varios niveles.</summary>
    public QueryBuilder<TRow> OrderBy<TValue>(Expression<Func<TRow, TValue>> column, bool descending = false)
    {
        _order.Add(new QueryOrderLayout(Row(column), descending));
        return this;
    }

    /// <summary>Solo las primeras <paramref name="rows"/> filas en el orden de <see cref="OrderBy{TValue}"/>.</summary>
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

/// <summary>Un elemento de datos de una consulta: una tabla leída, con sus filtros fijos y su unión con el anterior.</summary>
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

    /// <summary>Un filtro fijo sobre un campo de la tabla con la sintaxis de filtros (<c>"No"</c>, <c>"Open|Pending"</c>, <c>"-CM..CM"</c>).</summary>
    public QueryDataItem<T> Where<TValue>(Expression<Func<T, TValue>> field, string filter)
    {
        Filters.Add(new QueryFilterLayout(QueryExpressionHelper.Property(field), filter));
        return this;
    }

    /// <summary>
    /// Une otra tabla a esta: <see cref="QueryLink{TChild, TParent}.On{TValue}"/> dice por qué campos (salvo <see cref="QueryJoin.Cross"/>).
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

/// <summary>Un elemento de datos unido a otro anterior (<typeparamref name="TParent"/>).</summary>
public sealed class QueryLink<TChild, TParent> : QueryDataItem<TChild> where TChild : TableEntity where TParent : TableEntity
{
    internal QueryLink(object owner, int index, QueryDataItem parent, QueryJoin join) : base(owner, index, parent, join) { }

    /// <summary>Un par de campos que tienen que coincidir (varios <c>On</c>, todos a la vez).</summary>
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

/// <summary>Lo declarado por una consulta: lo que compila la plataforma.</summary>
public sealed record QueryLayout(
    IReadOnlyList<QueryDataItemLayout> DataItems,
    IReadOnlyList<QueryColumnLayout> Columns,
    IReadOnlyList<QueryFilterFieldLayout> FilterFields,
    IReadOnlyList<QueryFilterLayout> Having,
    IReadOnlyList<QueryOrderLayout> Order,
    int? Top);

/// <summary>Un elemento de datos: su tabla, de cuál cuelga y cómo, los pares de campos de la unión y sus filtros fijos.</summary>
public sealed record QueryDataItemLayout(int Index, Type Table, int? Parent, QueryJoin Join, IReadOnlyList<QueryLinkLayout> Links, IReadOnlyList<QueryFilterLayout> Filters);

/// <summary>Un par de campos de una unión: el del elemento unido y el del anterior.</summary>
public sealed record QueryLinkLayout(PropertyInfo Field, PropertyInfo ParentField);

/// <summary>Un filtro con la sintaxis de filtros sobre un campo.</summary>
public sealed record QueryFilterLayout(PropertyInfo Field, string Filter);

/// <summary>Una columna: la propiedad de la fila, qué calcula, de qué elemento de datos y campo, y la parte de fecha.</summary>
public sealed record QueryColumnLayout(PropertyInfo Column, QueryColumnMethod Method, int? DataItem, PropertyInfo? Source, DatePart? Part);

/// <summary>Un campo de filtro de la fila y el campo que filtra antes de agrupar.</summary>
public sealed record QueryFilterFieldLayout(PropertyInfo Field, int DataItem, PropertyInfo Source);

/// <summary>Un nivel del orden.</summary>
public sealed record QueryOrderLayout(PropertyInfo Column, bool Descending);
