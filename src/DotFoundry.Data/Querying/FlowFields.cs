using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Data.Querying;

/// <summary>
/// FlowFields (<see cref="ComputedKind.Flow"/>) as LINQ expressions: a subquery on the source table,
/// correlated with the row, that EF Core translates to a subselect. The list and the card project them in the same query
/// that loads the rows (one query, not one per row) and <see cref="TableQuery"/> uses them to sort and filter.
/// The source table comes from <c>sources</c>: the root <c>IQueryable</c> of that table in the same context.
/// </summary>
public static class FlowFields
{
    /// <summary>
    /// The drill-down filters of a calculated field: those of its calculation, on the source table, to open the
    /// list with what was summed or counted. A row field takes its value in the row; a constant comparison, its operator;
    /// <c>MatchesFilter</c>, its filter-syntax text; a FlowFilter field, whatever it has in <paramref name="scope"/>
    /// ("Filter totals by"), or nothing if empty (same as the total). Null if the field does not sum, count or read
    /// another table (a computed field has no drill-down).
    /// </summary>
    public static IReadOnlyList<ListFilter>? DrillDownFilters(FieldMetadata field, TableEntity row, FlowScope? scope = null)
    {
        if (field.Flow is not { } flow)
            return null;
        var filters = new List<ListFilter>();
        foreach (var filter in flow.Filters)
        {
            var key = filter.SourceField.Key;
            if (filter.Filter is { } text)
                filters.Add(ListFilter.Of(key, text));
            else if (filter.Field is { IsFlowFilter: true } flowFilter)
            {
                if (scope?.FilterOf(flowFilter) is { } value)
                    filters.Add(ListFilter.Of(key, value));
            }
            else if (filter.Field is { } with)
            {
                // No value means "empty": an equality filter with null would not filter and the list would show too much.
                var value = with.GetValue(row);
                filters.Add(value is null ? new ListFilter(key, ListOperator.IsEmpty) : new ListFilter(key, ListOperator.Equals, value));
            }
            else if (filter.In)
                filters.Add(new ListFilter(key, ListOperator.In, filter.Constant));
            else if (filter.Constant is null)
                filters.Add(new ListFilter(key, filter.Operator == ExpressionType.NotEqual ? ListOperator.IsNotEmpty : ListOperator.IsEmpty));
            else
                filters.Add(new ListFilter(key, filter.Operator switch
                {
                    ExpressionType.NotEqual => ListOperator.NotEquals,
                    ExpressionType.LessThan => ListOperator.LessThan,
                    ExpressionType.LessThanOrEqual => ListOperator.LessOrEqual,
                    ExpressionType.GreaterThan => ListOperator.GreaterThan,
                    ExpressionType.GreaterThanOrEqual => ListOperator.GreaterOrEqual,
                    _ => ListOperator.Equals,
                }, filter.Constant));
        }
        return filters;
    }

    /// <summary>
    /// The expression of the calculated field's value for the row <paramref name="entity"/> (of the table type).
    /// <paramref name="scope"/> provides the time for relative dates and the FlowFilter field values; without it, now and no filters.
    /// </summary>
    public static Expression Build(FieldMetadata field, Expression entity, Func<TableMetadata, IQueryable> sources, FlowScope? scope = null)
    {
        if (field.Computed is { Kind: ComputedKind.Sql, Sql: { } sql })
            return Computed(field, sql, entity, sources, scope);
        var flow = field.Flow ?? throw new ArgumentException($"'{field.Property.Name}' is not a calculated field.", nameof(field));
        var sourceType = flow.Source.ClrType;
        var row = Expression.Parameter(sourceType, "s");
        var now = scope?.Now ?? DateTimeOffset.UtcNow;

        Expression? predicate = null;
        foreach (var filter in flow.Filters)
        {
            // The source field can itself be calculated: its subquery goes inside this one.
            var left = filter.SourceField.IsCalculated
                ? TableQuery.ValueOf(flow.Source, filter.SourceField, row, sources, scope)
                : Expression.Property(row, filter.SourceField.Property);
            Expression condition;
            if (filter.Filter is { } text)
                condition = TableQuery.Condition(left, filter.SourceField.ClrType, ListFilter.Of(filter.SourceField.Key, text), now, values: filter.SourceField.Enum);
            else if (filter.Field is { IsFlowFilter: true } flowFilter)
            {
                // An empty FlowFilter field does not filter ("Filter totals by" not set).
                if (scope?.FilterOf(flowFilter) is not { } value)
                    continue;
                condition = TableQuery.Condition(left, filter.SourceField.ClrType, ListFilter.Of(flowFilter.Key, value), now, values: filter.SourceField.Enum);
            }
            else if (filter.In)
            {
                var itemType = left.Type;
                var list = Array.CreateInstance(itemType, ((Array)filter.Constant!).Length);
                Array.Copy((Array)filter.Constant!, list, list.Length);
                condition = Expression.Call(Contains.MakeGenericMethod(itemType), Expression.Constant(list), left);
            }
            else
            {
                Expression right = filter.Field is { } with
                    ? Value(with, entity, sources, scope)
                    : TableQuery.Parameter(filter.Constant, filter.SourceField.ClrType);
                (left, right) = Align(left, right);
                condition = Expression.MakeBinary(filter.Field is null ? filter.Operator : ExpressionType.Equal, left, right);
            }
            predicate = predicate is null ? condition : Expression.AndAlso(predicate, condition);
        }

        Expression source = sources(flow.Source).Expression;
        if (predicate is not null)
            source = Expression.Call(Where.MakeGenericMethod(sourceType), source, Expression.Quote(Expression.Lambda(predicate, row)));

        switch (flow.Method)
        {
            case FlowMethod.Count:
                return Expression.Call(Count.MakeGenericMethod(sourceType), source);
            case FlowMethod.Exist:
                return Expression.Call(Any.MakeGenericMethod(sourceType), source);
            case FlowMethod.Sum:
            {
                var selector = Expression.Lambda(TableQuery.ValueOf(flow.Source, flow.SourceField!, row, sources, scope), row);
                var sum = Expression.Call(Aggregate(nameof(Queryable.Sum), flow.SourceField!.ClrType).MakeGenericMethod(sourceType), source, Expression.Quote(selector));
                // The sum of a nullable column is nullable; with no rows it is 0.
                return sum.Type != field.ClrType ? Expression.Coalesce(sum, Expression.Default(field.ClrType)) : sum;
            }
            case FlowMethod.Average:
            {
                var selector = Expression.Lambda(AsNullable(TableQuery.ValueOf(flow.Source, flow.SourceField!, row, sources, scope)), row);
                return Expression.Call(Aggregate(nameof(Queryable.Average), selector.ReturnType).MakeGenericMethod(sourceType), source, Expression.Quote(selector));
            }
            case FlowMethod.Min:
            case FlowMethod.Max:
            {
                var selector = Expression.Lambda(AsNullable(TableQuery.ValueOf(flow.Source, flow.SourceField!, row, sources, scope)), row);
                var method = (flow.Method == FlowMethod.Min ? MinOf : MaxOf).MakeGenericMethod(sourceType, selector.ReturnType);
                return Expression.Call(method, source, Expression.Quote(selector));
            }
            case FlowMethod.Lookup:
            {
                // The first row by primary key, like a FlowField Lookup.
                var first = true;
                foreach (var key in flow.Source.PrimaryKey)
                {
                    var keySelector = Expression.Lambda(Expression.Property(row, key.Property), row);
                    var order = (first ? OrderBy : ThenBy).MakeGenericMethod(sourceType, key.ClrType);
                    source = Expression.Call(order, source, Expression.Quote(keySelector));
                    first = false;
                }
                var selector = Expression.Lambda(AsNullable(TableQuery.ValueOf(flow.Source, flow.SourceField!, row, sources, scope)), row);
                var projected = Expression.Call(Select.MakeGenericMethod(sourceType, selector.ReturnType), source, Expression.Quote(selector));
                return Expression.Call(FirstOrDefault.MakeGenericMethod(selector.ReturnType), projected);
            }
            default:
                throw new NotSupportedException($"Flow method {flow.Method} is not supported.");
        }
    }

    /// <summary>
    /// A <c>Sql</c> computed field: the body of its expression over the row <paramref name="entity"/>, with each FlowField
    /// or computed field it uses replaced by its own expression, so everything stays in the same query.
    /// </summary>
    private static Expression Computed(FieldMetadata field, LambdaExpression sql, Expression entity, Func<TableMetadata, IQueryable> sources, FlowScope? scope)
        => new RowFields(field.Owner, sql.Parameters[0], entity, sources, scope).Visit(sql.Body);

    /// <summary>Replaces <c>x.Field</c> in the expression with the field's value in the query row.</summary>
    private sealed class RowFields(TableMetadata table, ParameterExpression row, Expression entity, Func<TableMetadata, IQueryable> sources, FlowScope? scope) : ExpressionVisitor
    {
        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Expression != row || node.Member is not PropertyInfo property)
                return base.VisitMember(node);
            var field = table.Fields.FirstOrDefault(f => f.Property.Name == property.Name);
            return field is not null ? TableQuery.ValueOf(table, field, entity, sources, scope) : Expression.Property(entity, property);
        }

        protected override Expression VisitParameter(ParameterExpression node) => node == row ? entity : node;
    }

    /// <summary>
    /// The value of a row field the source table is compared with. A calculated field of a table extension is
    /// calculated over the extended row, so the field can belong to that row or to its companion (projected by SystemId).
    /// </summary>
    private static Expression Value(FieldMetadata field, Expression entity, Func<TableMetadata, IQueryable> sources, FlowScope? scope)
    {
        if (field.Property.DeclaringType!.IsAssignableFrom(entity.Type))
            return Expression.Property(entity, field.Property);
        if (field.IsExtensionField)
            return TableQuery.ValueOf(field.Owner.Extends!, field, entity, sources, scope);
        throw new ListQueryException($"'{field.Key}' is not a field of {entity.Type.Name}.");
    }

    /// <summary>
    /// Loads rows with their calculated fields and table extension rows in a single query: projects the row,
    /// each subquery and each companion, and on return puts each value in its property (which EF Core ignores, so it is not
    /// saved) and each companion next to its row (<see cref="TableEntity.AttachExtension"/>).
    /// </summary>
    public static async Task<IReadOnlyList<TableEntity>> LoadAsync(IQueryable source, TableMetadata table, Func<TableMetadata, IQueryable> sources, CancellationToken cancellationToken = default)
        => await LoadAsync(source, table, sources, include: null, includeExtension: null, scope: null, cancellationToken);

    /// <summary>
    /// Like <see cref="LoadAsync(IQueryable, TableMetadata, Func{TableMetadata, IQueryable}, CancellationToken)"/>, but
    /// calculates only the fields <paramref name="include"/> accepts and loads only the table extensions
    /// <paramref name="includeExtension"/> accepts (the rest keep their default value): this is how the table
    /// service leaves out what the acting user cannot read. <paramref name="scope"/> resolves the filters of calculated
    /// fields (relative dates and FlowFilter fields, <see cref="FlowScope.From"/>).
    /// </summary>
    public static async Task<IReadOnlyList<TableEntity>> LoadAsync(IQueryable source, TableMetadata table, Func<TableMetadata, IQueryable> sources,
        Func<FieldMetadata, bool>? include, Func<TableMetadata, bool>? includeExtension = null, FlowScope? scope = null, CancellationToken cancellationToken = default)
    {
        var extensions = table.Extensions.Where(e => includeExtension is null || includeExtension(e)).ToList();
        var flows = table.FlowFields.Concat(extensions.SelectMany(e => e.FlowFields)).Where(f => include is null || include(f)).ToList();
        if (flows.Count == 0 && extensions.Count == 0)
            return await TableQuery.ToListAsync(source, cancellationToken);

        var entity = Expression.Parameter(table.ClrType, "e");
        var values = flows.Select(f => (Expression)Expression.Convert(TableQuery.ValueOf(table, f, entity, sources, scope), typeof(object)));
        var companions = extensions.Select(e => (Expression)Expression.Convert(ExtensionRow(e, entity, sources), typeof(TableEntity)));
        var init = Expression.MemberInit(
            Expression.New(typeof(FlowRow)),
            Expression.Bind(typeof(FlowRow).GetProperty(nameof(FlowRow.Entity))!, entity),
            Expression.Bind(typeof(FlowRow).GetProperty(nameof(FlowRow.Values))!, Expression.NewArrayInit(typeof(object), values)),
            Expression.Bind(typeof(FlowRow).GetProperty(nameof(FlowRow.Extensions))!, Expression.NewArrayInit(typeof(TableEntity), companions)));
        var projection = Expression.Call(Select.MakeGenericMethod(table.ClrType, typeof(FlowRow)), source.Expression, Expression.Quote(Expression.Lambda(init, entity)));
        var rows = await source.Provider.CreateQuery<FlowRow>(projection).ToListAsync(cancellationToken);

        foreach (var row in rows)
        {
            for (var i = 0; i < row.Extensions.Length; i++)
            {
                if (row.Extensions[i] is TableExtension companion)
                {
                    companion.IsPersisted = true;
                    row.Entity.AttachExtension(companion);
                }
            }
            for (var i = 0; i < flows.Count; i++)
                flows[i].SetValue(row.Entity, row.Values[i]);
        }
        return rows.Select(r => r.Entity).ToList();
    }

    /// <summary>The table extension companion row for the row <paramref name="entity"/>: <c>ext.Where(x => x.SystemId == e.SystemId).FirstOrDefault()</c>, or null.</summary>
    public static Expression ExtensionRow(TableMetadata extension, Expression entity, Func<TableMetadata, IQueryable> sources)
        => Expression.Call(FirstOrDefault.MakeGenericMethod(extension.ClrType), ExtensionRows(extension, entity, sources));

    /// <summary>The companion row query (zero or one row), to project one of its values with <c>Select(...).FirstOrDefault()</c>.</summary>
    public static Expression ExtensionRows(TableMetadata extension, Expression entity, Func<TableMetadata, IQueryable> sources)
    {
        var row = Expression.Parameter(extension.ClrType, "x");
        var predicate = Expression.Lambda(Expression.Equal(
            Expression.Property(row, nameof(TableEntity.SystemId)),
            Expression.Property(entity, nameof(TableEntity.SystemId))), row);
        return Expression.Call(Where.MakeGenericMethod(extension.ClrType), sources(extension).Expression, Expression.Quote(predicate));
    }

    /// <summary>A row, its calculated field values and its extension rows, in the order requested.</summary>
    public sealed class FlowRow
    {
        public TableEntity Entity { get; set; } = null!;
        public object?[] Values { get; set; } = [];
        public TableEntity?[] Extensions { get; set; } = [];
    }

    /// <summary>Aligns the nullability of both sides of a comparison (<c>int</c> with <c>int?</c>).</summary>
    private static (Expression Left, Expression Right) Align(Expression left, Expression right)
    {
        if (left.Type == right.Type) return (left, right);
        if (Nullable.GetUnderlyingType(left.Type) == right.Type) return (left, Expression.Convert(right, left.Type));
        if (Nullable.GetUnderlyingType(right.Type) == left.Type) return (Expression.Convert(left, right.Type), right);
        return (left, right);
    }

    private static Expression AsNullable(Expression value) =>
        value.Type.IsValueType && Nullable.GetUnderlyingType(value.Type) is null ? Expression.Convert(value, typeof(Nullable<>).MakeGenericType(value.Type)) : value;

    /// <summary>The <c>Sum</c> or <c>Average</c> overload whose selector returns <paramref name="type"/>.</summary>
    private static MethodInfo Aggregate(string name, Type type) => typeof(Queryable).GetMethods()
        .Single(m => m.Name == name && m.GetParameters().Length == 2
            && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments() is [_, var result] && result == type);

    private static readonly MethodInfo Where = typeof(Queryable).GetMethods()
        .Single(m => m.Name == nameof(Queryable.Where) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2);
    private static readonly MethodInfo Select = typeof(Queryable).GetMethods()
        .Single(m => m.Name == nameof(Queryable.Select) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2);
    private static readonly MethodInfo OrderBy = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.OrderBy) && m.GetParameters().Length == 2);
    private static readonly MethodInfo ThenBy = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.ThenBy) && m.GetParameters().Length == 2);
    private static readonly MethodInfo Contains = typeof(Enumerable).GetMethods().Single(m => m.Name == nameof(Enumerable.Contains) && m.GetParameters().Length == 2);
    private static readonly MethodInfo Count = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.Count) && m.GetParameters().Length == 1);
    private static readonly MethodInfo Any = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.Any) && m.GetParameters().Length == 1);
    private static readonly MethodInfo FirstOrDefault = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.FirstOrDefault) && m.GetParameters().Length == 1);
    private static readonly MethodInfo MinOf = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.Min) && m.GetParameters().Length == 2 && m.GetGenericArguments().Length == 2);
    private static readonly MethodInfo MaxOf = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.Max) && m.GetParameters().Length == 2 && m.GetGenericArguments().Length == 2);
}
