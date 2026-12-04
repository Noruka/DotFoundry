using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Queries;

/// <summary>
/// The row of a query: a public property with <c>get; set;</c> per column, without <c>[Field]</c> (the name is the
/// property's in snake_case) and without columns in PostgreSQL. It inherits from <see cref="TableEntity"/> so a
/// <c>ListPage</c>, widgets, an <c>ApiPage</c> and <see cref="IDataContext.Query{TEntity}()"/> can read it as a read-only
/// table. The platform computes <see cref="TableEntity.SystemId"/> from the grouped columns' values; nothing is stored.
/// </summary>
public abstract class QueryRow : TableEntity
{
}

/// <summary>
/// A declarative query: the tables it reads, how they are joined, which columns it groups or sums and with which
/// filters. The platform translates it into a single SQL query. It carries <see cref="QueryAttribute"/> with its name.
/// </summary>
public abstract class QueryDefinition
{
    internal QueryDefinition() { }

    /// <summary>The row type (<see cref="QueryRow"/>).</summary>
    public abstract Type RowType { get; }

    /// <summary>Runs the declaration and returns what it declares.</summary>
    public abstract QueryLayout Describe();
}

/// <inheritdoc cref="QueryDefinition"/>
public abstract class QueryDefinition<TRow> : QueryDefinition where TRow : QueryRow
{
    public sealed override Type RowType => typeof(TRow);

    /// <summary>Declares the query: <c>q.From&lt;T&gt;()</c>, joins, columns, filters and order.</summary>
    protected abstract void Build(QueryBuilder<TRow> q);

    public sealed override QueryLayout Describe()
    {
        var builder = new QueryBuilder<TRow>();
        Build(builder);
        return builder.ToLayout();
    }
}

/// <summary>The query's name (snake_case, unique in the extension like a table's) on its <see cref="QueryDefinition{TRow}"/>.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class QueryAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

/// <summary>How a data item is joined to the previous one.</summary>
public enum QueryJoin
{
    /// <summary>Only rows with a match on both sides.</summary>
    Inner,
    /// <summary>All rows of the previous item, matched or not (this item's columns are empty when unmatched).</summary>
    Left,
    /// <summary>Each row of the previous item with each row of this one, unconditionally.</summary>
    Cross,
}

/// <summary>The part of a date a column groups by.</summary>
public enum DatePart
{
    Year,
    /// <summary>The month number (1 to 12).</summary>
    Month,
    /// <summary>The day of the month (1 to 31).</summary>
    Day,
}

/// <summary>What a query column computes.</summary>
public enum QueryColumnMethod
{
    /// <summary>The value as is; if the query has any total, it groups by it.</summary>
    Group,
    Sum,
    Average,
    Min,
    Max,
    /// <summary>How many rows (or how many with a match in a data item).</summary>
    Count,
}

/// <summary>The filters set on a query when reading it from code (<see cref="IDataContext.Query{TRow}(Action{QueryFilters{TRow}})"/>).</summary>
public sealed class QueryFilters<TRow> where TRow : QueryRow
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    /// <summary>The filters set, by property name.</summary>
    public IReadOnlyDictionary<string, string> Values => _values;

    /// <summary>
    /// Sets a filter in filter syntax (<c>"-CY..CY"</c>, <c>"C0001|C0002"</c>) on a filter field
    /// (<see cref="QueryBuilder{TRow}.FilterField{T, TValue}"/>, applied before grouping) or on a column (after).
    /// </summary>
    public QueryFilters<TRow> Set<TValue>(Expression<Func<TRow, TValue>> field, string filter)
    {
        _values[QueryExpressionHelper.Property(field).Name] = filter;
        return this;
    }
}

internal static class QueryExpressionHelper
{
    public static PropertyInfo Property<TEntity, TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var body = selector.Body is UnaryExpression { NodeType: ExpressionType.Convert } unary ? unary.Operand : selector.Body;
        if (body is MemberExpression { Member: PropertyInfo property } member && member.Expression == selector.Parameters[0])
            return property;
        throw new ArgumentException($"'{selector}' must select a property of {typeof(TEntity).Name} (x => x.Field).", nameof(selector));
    }
}
