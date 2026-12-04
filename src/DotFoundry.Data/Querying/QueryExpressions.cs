using System.ComponentModel;
using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Metadata;
using DotFoundry.Queries;
using DotFoundry.Tables;

namespace DotFoundry.Data.Querying;

/// <summary>
/// The rows of a declarative query as a single <see cref="IQueryable"/> that EF Core translates to one SQL
/// statement: each data item is its table's query (with the company filter, its fixed filters and the filter fields
/// set), combined with <c>SelectMany</c> (<c>JOIN</c>, <c>LEFT JOIN</c> with <c>DefaultIfEmpty</c>, <c>CROSS JOIN</c>), grouped
/// if there are totals, and projected to the row; then column filters (<c>HAVING</c>), sort order and <c>Top</c>. The
/// <see cref="TableEntity.SystemId"/> of each row is a uuid derived from its grouped column values (<see cref="RowId"/>):
/// the same on every read, so the list selects and pages by it.
/// </summary>
public static class QueryExpressions
{
    /// <summary>
    /// <c>md5(text)::uuid</c> in PostgreSQL (registered by <see cref="PlatformDbContext"/>): the stable id of a query row.
    /// </summary>
    public static Guid RowId(string text) => throw new NotSupportedException("RowId only runs inside a query translated to SQL.");

    internal static readonly MethodInfo RowIdMethod = typeof(QueryExpressions).GetMethod(nameof(RowId))!;

    /// <summary>The query rows of <paramref name="table"/>, with the filter fields from <paramref name="scope"/>.</summary>
    public static IQueryable Build(PlatformDbContext context, TableMetadata table, FlowScope? scope)
    {
        var query = table.Query ?? throw new ArgumentException($"{table.ClrType.Name} is not a query row.", nameof(table));
        var now = scope?.Now ?? DateTimeOffset.UtcNow;
        var items = query.DataItems;
        if (items.Count == 0 || items.Count > MetadataCompiler.MaxQueryDataItems)
            throw new InvalidOperationException($"Query {table.ClrType.Name} has {items.Count} data items.");

        // The intermediate row: one slot per data item (unused slots are object).
        var slotTypes = Enumerable.Range(0, MetadataCompiler.MaxQueryDataItems).Select(i => i < items.Count ? items[i].Table.ClrType : typeof(object)).ToArray();
        var slots = typeof(QueryItems<,,,,,,,>).MakeGenericType(slotTypes);
        MemberInfo Slot(int index) => slots.GetProperty("I" + index)!;

        // The From item.
        var first = Source(context, query, items[0], scope, now);
        var x0 = Expression.Parameter(items[0].Table.ClrType, "x");
        var current = Call(QueryableSelect, [items[0].Table.ClrType, slots], first.Expression,
            Expression.Quote(Expression.Lambda(Expression.MemberInit(Expression.New(slots), Expression.Bind(Slot(0), x0)), x0)));

        // Each join: e => source.Where(x => x.Field == e.Parent.Field [&& …])[.DefaultIfEmpty()], (e, x) => { …e, Ik = x }.
        for (var k = 1; k < items.Count; k++)
        {
            var item = items[k];
            var type = item.Table.ClrType;
            var source = Source(context, query, item, scope, now).Expression;
            var e = Expression.Parameter(slots, "e");
            var x = Expression.Parameter(type, "x");
            Expression collection = source;
            if (item.Join != QueryJoin.Cross)
            {
                var parent = Expression.Property(e, "I" + item.Parent!.Value);
                Expression? condition = null;
                foreach (var (field, parentField) in item.Links)
                {
                    var equal = Equal(Expression.Property(x, field.Property), Expression.Property(parent, parentField.Property));
                    condition = condition is null ? equal : Expression.AndAlso(condition, equal);
                }
                collection = Expression.Call(QueryableWhere.MakeGenericMethod(type), source, Expression.Quote(Expression.Lambda(condition!, x)));
                if (item.Join == QueryJoin.Left)
                    collection = Expression.Call(QueryableDefaultIfEmpty.MakeGenericMethod(type), collection);
            }
            var collectionSelector = Expression.Lambda(typeof(Func<,>).MakeGenericType(slots, typeof(IEnumerable<>).MakeGenericType(type)), collection, e);
            var e2 = Expression.Parameter(slots, "e");
            var bindings = Enumerable.Range(0, k).Select(i => (MemberBinding)Expression.Bind(Slot(i), Expression.Property(e2, "I" + i))).Append(Expression.Bind(Slot(k), x));
            var result = Expression.Lambda(Expression.MemberInit(Expression.New(slots), bindings), e2, x);
            current = Expression.Call(QueryableSelectMany.MakeGenericMethod(slots, type, slots), current, Expression.Quote(collectionSelector), Expression.Quote(result));
        }

        // The row: grouped if there are totals.
        var rowType = table.ClrType;
        var row = Expression.Parameter(slots, "e");
        Expression projected;
        if (query.IsGrouped)
        {
            var groups = query.Columns.Where(c => c.Method == QueryColumnMethod.Group).ToList();
            Expression key = groups.Count == 0
                ? Expression.Constant(0)
                : Expression.MemberInit(Expression.New(rowType), groups.Select(c => Expression.Bind(c.Field.Property, Value(c, row, slots))));
            var keyLambda = Expression.Lambda(key, row);
            var grouped = Expression.Call(QueryableGroupBy.MakeGenericMethod(slots, key.Type), current, Expression.Quote(keyLambda));
            var g = Expression.Parameter(typeof(IGrouping<,>).MakeGenericType(key.Type, slots), "g");
            var keyOf = Expression.Property(g, "Key");
            var bindings = new List<MemberBinding>();
            foreach (var column in query.Columns)
            {
                var value = column.Method == QueryColumnMethod.Group
                    ? Expression.Property(keyOf, column.Field.Property)
                    : Aggregate(column, g, slots);
                bindings.Add(Expression.Bind(column.Field.Property, value));
            }
            var idParts = groups.Count == 0 ? [] : groups.Select(c => (Expression)Expression.Property(keyOf, c.Field.Property)).ToList();
            bindings.Add(Expression.Bind(rowType.GetProperty(nameof(TableEntity.SystemId))!, Id(idParts, groups.Select(c => c.Field).ToList())));
            projected = Call(QueryableSelect, [g.Type, rowType], grouped, Expression.Quote(Expression.Lambda(Expression.MemberInit(Expression.New(rowType), bindings), g)));
        }
        else
        {
            var values = query.Columns.Select(c => (Column: c, Value: Value(c, row, slots))).ToList();
            var bindings = values.Select(v => (MemberBinding)Expression.Bind(v.Column.Field.Property, v.Value)).ToList();
            bindings.Add(Expression.Bind(rowType.GetProperty(nameof(TableEntity.SystemId))!, Id([.. values.Select(v => v.Value)], [.. values.Select(v => v.Column.Field)])));
            projected = Call(QueryableSelect, [slots, rowType], current, Expression.Quote(Expression.Lambda(Expression.MemberInit(Expression.New(rowType), bindings), row)));
        }

        var rows = context.Query(items[0].Table).Provider.CreateQuery(projected);
        // Column filters, after grouping (HAVING), and the sort order with its limit.
        if (query.Having.Count > 0)
            rows = TableQuery.Where(rows, table, [.. query.Having.Select(h => ListFilter.Of(h.Field.Key, h.Filter))], now);
        if (query.Top is { } top)
        {
            rows = TableQuery.OrderBy(rows, table, []);
            rows = rows.Provider.CreateQuery(Expression.Call(QueryableTake.MakeGenericMethod(rowType), rows.Expression, Expression.Constant(top)));
        }
        return rows;
    }

    /// <summary>The query's sort order and grouped columns, used when the list does not request another (<see cref="TableQuery.OrderBy"/>).</summary>
    internal static IEnumerable<(FieldMetadata Field, bool Descending)> DefaultOrder(QueryMetadata query)
        => query.Order.Concat(query.Columns.Where(c => c.Method == QueryColumnMethod.Group && query.Order.All(o => o.Column != c.Field)).Select(c => (c.Field, false)));

    /// <summary>The query of a data item's table with its fixed filters and the filter fields that filter it.</summary>
    private static IQueryable Source(PlatformDbContext context, QueryMetadata query, QueryDataItemMetadata item, FlowScope? scope, DateTimeOffset now)
    {
        var filters = item.Filters.Select(f => ListFilter.Of(f.Field.Key, f.Filter)).ToList();
        foreach (var filter in query.FilterFields.Where(f => f.DataItem == item.Index))
        {
            if (scope?.FilterOf(filter.Field) is { } text)
                filters.Add(ListFilter.Of(filter.Source.Key, text));
        }
        IQueryable source = context.Query(item.Table);
        return filters.Count == 0 ? source : TableQuery.Where(source, item.Table, filters, now, context.Query);
    }

    /// <summary>The value of a non-total column for the intermediate row <paramref name="row"/>, with the column type.</summary>
    private static Expression Value(QueryColumnMetadata column, Expression row, Type slots)
    {
        var value = SourceValue(column, row);
        if (column.Part is { } part)
        {
            var date = Nullable.GetUnderlyingType(value.Type) is not null ? Expression.Property(value, "Value") : value;
            Expression number = Expression.Property(date, part.ToString());
            if (Nullable.GetUnderlyingType(value.Type) is not null || column.Field.ClrType == typeof(int?))
            {
                // A date that can be missing: null if missing, otherwise the part.
                number = Expression.Convert(number, typeof(int?));
                if (Nullable.GetUnderlyingType(value.Type) is not null)
                    number = Expression.Condition(Expression.Equal(value, Expression.Constant(null, value.Type)), Expression.Constant(null, typeof(int?)), number);
            }
            return Fit(number, column.Field.ClrType);
        }
        return Fit(value, column.Field.ClrType);
    }

    /// <summary>The column's source field in its slot of the intermediate row.</summary>
    private static Expression SourceValue(QueryColumnMetadata column, Expression row)
        => Expression.Property(Expression.Property(row, "I" + column.DataItem!.Value), column.Source!.Property);

    /// <summary>A total over group <paramref name="g"/>: Sum, Average, Min, Max or Count.</summary>
    private static Expression Aggregate(QueryColumnMetadata column, ParameterExpression g, Type slots)
    {
        var target = column.Field.ClrType;
        var e = Expression.Parameter(slots, "e");
        if (column.Method == QueryColumnMethod.Count)
        {
            var count = Nullable.GetUnderlyingType(target) ?? target;
            var name = count == typeof(long) ? nameof(Enumerable.LongCount) : nameof(Enumerable.Count);
            Expression result = column.DataItem is { } index
                ? Expression.Call(EnumerableMethod(name, 2).MakeGenericMethod(slots), g, Expression.Lambda(
                    Expression.NotEqual(Expression.Property(e, "I" + index), Expression.Constant(null, slots.GetProperty("I" + index)!.PropertyType)), e))
                : Expression.Call(EnumerableMethod(name, 1).MakeGenericMethod(slots), g);
            return Fit(result, target);
        }
        var value = SourceValue(column, e);
        // Over an item that can be missing or a nullable field, the value is nullable: the total ignores missing ones.
        var underlying = Nullable.GetUnderlyingType(value.Type) ?? value.Type;
        if (underlying.IsValueType && Nullable.GetUnderlyingType(value.Type) is null)
            value = Expression.Convert(value, typeof(Nullable<>).MakeGenericType(underlying));
        var selector = Expression.Lambda(value, e);
        Expression aggregate = column.Method switch
        {
            QueryColumnMethod.Sum => Expression.Call(Numeric(nameof(System.Linq.Enumerable.Sum), value.Type).MakeGenericMethod(slots), g, selector),
            QueryColumnMethod.Average => Expression.Call(Numeric(nameof(System.Linq.Enumerable.Average), value.Type).MakeGenericMethod(slots), g, selector),
            QueryColumnMethod.Min => Expression.Call(EnumerableMethod(nameof(System.Linq.Enumerable.Min), 2, generic: 2).MakeGenericMethod(slots, value.Type), g, selector),
            QueryColumnMethod.Max => Expression.Call(EnumerableMethod(nameof(System.Linq.Enumerable.Max), 2, generic: 2).MakeGenericMethod(slots, value.Type), g, selector),
            _ => throw new NotSupportedException(column.Method.ToString()),
        };
        // A sum with no values is 0, not null, if the column is not nullable.
        if (column.Method == QueryColumnMethod.Sum && Nullable.GetUnderlyingType(target) is null && Nullable.GetUnderlyingType(aggregate.Type) is { } inner)
            aggregate = Expression.Coalesce(aggregate, Expression.Constant(Activator.CreateInstance(inner), inner));
        return Fit(aggregate, target);
    }

    /// <summary>
    /// The row id: <see cref="RowId"/> over the text of the values separated by <c>|</c> (empty if missing). An
    /// extensible enum is excluded (its conversion depends on the environment); with no values, the same id for the single row.
    /// </summary>
    private static Expression Id(IReadOnlyList<Expression> values, IReadOnlyList<FieldMetadata> fields)
    {
        Expression? text = null;
        for (var i = 0; i < values.Count; i++)
        {
            if (fields[i].Enum is { IsExtensible: true }) continue;
            var part = Text(values[i]);
            text = text is null ? part : Expression.Add(Expression.Add(text, Expression.Constant("|"), Concat), part, Concat);
        }
        return Expression.Call(RowIdMethod, text ?? Expression.Constant(string.Empty));
    }

    /// <summary>The text of a value for the id: <c>COALESCE(CAST(value AS text), '')</c> in SQL.</summary>
    private static Expression Text(Expression value)
    {
        if (value.Type == typeof(string))
            return Expression.Coalesce(value, Expression.Constant(string.Empty));
        var underlying = Nullable.GetUnderlyingType(value.Type);
        var plain = underlying is null ? value : Expression.Property(value, "Value");
        if (plain.Type.IsEnum)
            plain = Expression.Convert(plain, Enum.GetUnderlyingType(plain.Type));
        Expression text = Expression.Call(plain, plain.Type.GetMethod(nameof(ToString), Type.EmptyTypes)!);
        return underlying is null ? text : Expression.Condition(Expression.Equal(value, Expression.Constant(null, value.Type)), Expression.Constant(string.Empty), text);
    }

    /// <summary>Equality of two join fields, with both of the same type (nullable if either is).</summary>
    private static Expression Equal(Expression left, Expression right)
    {
        if (left.Type != right.Type)
        {
            var nullable = typeof(Nullable<>).MakeGenericType(Nullable.GetUnderlyingType(left.Type) ?? left.Type);
            left = left.Type == nullable ? left : Expression.Convert(left, nullable);
            right = right.Type == nullable ? right : Expression.Convert(right, nullable);
        }
        return Expression.Equal(left, right);
    }

    /// <summary>The value with the column type.</summary>
    private static Expression Fit(Expression value, Type type) => value.Type == type ? value : Expression.Convert(value, type);

    private static Expression Call(MethodInfo definition, Type[] arguments, Expression source, Expression lambda)
        => Expression.Call(definition.MakeGenericMethod(arguments), source, lambda);

    private static MethodInfo EnumerableMethod(string name, int parameters, int generic = 1)
        => typeof(System.Linq.Enumerable).GetMethods().Single(m => m.Name == name && m.GetParameters().Length == parameters && m.GetGenericArguments().Length == generic
            && (parameters == 1 || m.GetParameters()[1].ParameterType.GetGenericArguments().Length == 2));

    /// <summary><c>Enumerable.Sum</c>/<c>Average</c> with a selector returning <paramref name="type"/>.</summary>
    private static MethodInfo Numeric(string name, Type type)
        => typeof(System.Linq.Enumerable).GetMethods().Single(m => m.Name == name && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1
            && m.GetParameters().Length == 2 && m.GetParameters()[1].ParameterType.GetGenericArguments()[1] == type);

    private static readonly MethodInfo Concat = typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string)])!;
    private static readonly MethodInfo QueryableSelect = typeof(Queryable).GetMethods()
        .Single(m => m.Name == nameof(Queryable.Select) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2);
    private static readonly MethodInfo QueryableWhere = typeof(Queryable).GetMethods()
        .Single(m => m.Name == nameof(Queryable.Where) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2);
    private static readonly MethodInfo QueryableDefaultIfEmpty = typeof(Queryable).GetMethods()
        .Single(m => m.Name == nameof(Queryable.DefaultIfEmpty) && m.GetParameters().Length == 1);
    private static readonly MethodInfo QueryableSelectMany = typeof(Queryable).GetMethods()
        .Single(m => m.Name == nameof(Queryable.SelectMany) && m.GetParameters().Length == 3
            && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2);
    private static readonly MethodInfo QueryableGroupBy = typeof(Queryable).GetMethods()
        .Single(m => m.Name == nameof(Queryable.GroupBy) && m.GetParameters().Length == 2 && m.GetGenericArguments().Length == 2);
    private static readonly MethodInfo QueryableTake = typeof(Queryable).GetMethods()
        .Single(m => m.Name == nameof(Queryable.Take) && m.GetParameters()[1].ParameterType == typeof(int));
}

/// <summary>The intermediate row of a query while its data items are joined (one per slot). Internal use.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class QueryItems<T0, T1, T2, T3, T4, T5, T6, T7>
{
    public T0 I0 { get; set; } = default!;
    public T1 I1 { get; set; } = default!;
    public T2 I2 { get; set; } = default!;
    public T3 I3 { get; set; } = default!;
    public T4 I4 { get; set; } = default!;
    public T5 I5 { get; set; } = default!;
    public T6 I6 { get; set; } = default!;
    public T7 I7 { get; set; } = default!;
}
