using System.Collections;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Metadata;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Data.Querying;

/// <summary>
/// Generic queries over a table known only by its metadata: filters, sorts and pages an <see cref="IQueryable"/>
/// whose element type is the <see cref="TableMetadata.ClrType"/>, building the expressions at run time so
/// EF Core translates them to SQL. Used by the generic list, bulk delete and OData.
/// Text is compared case-insensitively (<c>ILIKE</c> in PostgreSQL). The sort order the list requests is completed with
/// the primary key so paging is stable.
/// </summary>
public static class TableQuery
{
    /// <summary>
    /// Applies filters, sort order and range. <paramref name="now"/> resolves "today", "this week", "in the last 7 days" and the
    /// relative dates in filters (<c>&lt;t</c>, <c>-CM..CM</c>); <paramref name="sources"/> provides the root of another table in the
    /// same context, to sort or filter by a calculated field. Filters on a FlowFilter field do not filter rows:
    /// they go to the calculated fields that use it (<see cref="FlowScope"/>).
    /// </summary>
    public static IQueryable Apply(IQueryable source, TableMetadata table, ListQuery query, DateTimeOffset now, Func<TableMetadata, IQueryable>? sources = null)
    {
        var scope = FlowScope.From(table, query.Filters, now);
        var result = Where(source, table, query.Filters, now, sources);
        result = Search(result, table, query, sources);
        result = Restrict(result, table, query, sources);
        result = OrderBy(result, table, query.Sort, sources, scope);
        if (query.Skip > 0)
            result = Call(result, SkipMethod, Expression.Constant(query.Skip));
        if (query.Take is { } take)
            result = Call(result, TakeMethod, Expression.Constant(take));
        return result;
    }

    /// <summary>Filters only (to count, or to delete everything matching the selection).</summary>
    public static IQueryable Where(IQueryable source, TableMetadata table, IEnumerable<ListFilter> filters, DateTimeOffset now, Func<TableMetadata, IQueryable>? sources = null)
    {
        var inMemory = source.Provider is EnumerableQuery;
        var list = filters.ToList();
        var scope = FlowScope.From(table, list, now);
        foreach (var filter in list)
        {
            if (filter.IsSearch)
            {
                if (SearchPredicate(table, filter.Value?.ToString(), (filter.ValueEnd?.ToString() ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries), now, inMemory, sources) is { } search)
                    source = Call(source, WhereMethod, Expression.Quote(search));
                continue;
            }
            if (table.FindField(filter.Property) is { IsFlowFilter: true })
                continue;
            source = Call(source, WhereMethod, Expression.Quote(Predicate(table, filter, now, inMemory, sources, scope)));
        }
        return source;
    }

    /// <summary>The <see cref="ListQuery.Condition"/> condition, if any.</summary>
    public static IQueryable Restrict(IQueryable source, TableMetadata table, ListQuery query, Func<TableMetadata, IQueryable>? sources = null)
    {
        if (query.Condition is null)
            return source;
        var parameter = Expression.Parameter(table.ClrType, "e");
        return Call(source, WhereMethod, Expression.Quote(Expression.Lambda(query.Condition(parameter, sources), parameter)));
    }

    /// <summary>
    /// The search text of <see cref="ListQuery.Search"/>: "contains" in any of the text fields of
    /// <see cref="ListQuery.SearchIn"/> (with OR, unlike column filters), like a lookup's search box.
    /// </summary>
    public static IQueryable Search(IQueryable source, TableMetadata table, ListQuery query, Func<TableMetadata, IQueryable>? sources = null)
    {
        if (string.IsNullOrWhiteSpace(query.Search) || query.SearchIn.Count == 0)
            return source;
        var inMemory = source.Provider is EnumerableQuery;
        return SearchPredicate(table, query.Search, query.SearchIn, DateTimeOffset.UtcNow, inMemory, sources, textOnly: true) is { } predicate
            ? Call(source, WhereMethod, Expression.Quote(predicate))
            : source;
    }

    /// <summary>
    /// The search box condition: "contains" in text fields and, in the others, equality with the text if it parses as
    /// a value of their type (a number, a date, yes/no) or the values of an enum whose caption contains it. With OR. Null if
    /// there is no text or no field can hold that value (then nothing is filtered if there were no fields, and nothing matches if there were).
    /// </summary>
    private static LambdaExpression? SearchPredicate(TableMetadata table, string? text, IEnumerable<string> fields, DateTimeOffset now, bool inMemory,
        Func<TableMetadata, IQueryable>? sources, bool textOnly = false)
    {
        var search = text?.Trim();
        var names = fields.ToList();
        if (string.IsNullOrEmpty(search) || names.Count == 0)
            return null;
        var parameter = Expression.Parameter(table.ClrType, "e");
        Expression? body = null;
        foreach (var name in names)
        {
            if (table.FindField(name) is not { } field || !field.IsSearchable)
                continue;
            if (field.IsExtensionField && field.Owner != table && sources is null)
                continue;
            var type = Nullable.GetUnderlyingType(field.ClrType) ?? field.ClrType;
            if (textOnly && type != typeof(string))
                continue;
            var value = ValueOf(table, field, parameter, sources);
            Expression? match;
            if (type == typeof(string))
                match = Text(value, new ListFilter(field.Key, ListOperator.Contains, search), inMemory);
            else if (EnumMetadata.IsEnum(type))
            {
                var chosen = field.Enum?.Values.Where(v => v.Caption.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                    || v.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).Select(v => v.Value).ToList() ?? [];
                match = chosen.Count == 0 ? null : Choice(value, new ListFilter(field.Key, ListOperator.In, chosen), type, field.Enum);
            }
            else
            {
                match = null;
                try
                {
                    // Only if the text is a value of the type (the same a filter accepts): "1000" finds invoice 1000.
                    if (Convert(search, type, field.Enum) is not null)
                        match = Condition(value, field.ClrType, new ListFilter(field.Key, ListOperator.Equals, search), now, inMemory, field.Enum);
                }
                catch (Exception ex) when (ex is ListQueryException or FormatException or InvalidCastException or OverflowException or ArgumentException)
                {
                    match = null;
                }
            }
            if (match is not null)
                body = body is null ? match : Expression.OrElse(body, match);
        }
        // A lookup search box without text fields does not filter; a list search box where no field can hold
        // that value returns no rows.
        if (body is null && textOnly)
            return null;
        return Expression.Lambda(body ?? Expression.Constant(false), parameter);
    }

    /// <summary>
    /// The field value for the row <paramref name="entity"/>: the property, the subquery if calculated, or the
    /// projection over the companion row if a table extension adds it (<c>ext.Where(x => x.SystemId == e.SystemId).Select(x => x.Field).FirstOrDefault()</c>).
    /// </summary>
    public static Expression ValueOf(TableMetadata table, FieldMetadata field, Expression entity, Func<TableMetadata, IQueryable>? sources, FlowScope? scope = null)
    {
        if (field.IsExtensionField && field.Owner != table)
        {
            if (sources is null)
                throw new ListQueryException($"The field '{field.Key}' of a table extension needs the table sources to be queried.");
            // An extension calculated field has no column: it is calculated over the extended row, whether or not there is a companion row.
            if (field.IsCalculated)
                return FlowFields.Build(field, entity, sources, scope);
            var row = Expression.Parameter(field.Owner.ClrType, "x");
            var value = ValueOf(field.Owner, field, row, sources, scope);
            var selector = Expression.Lambda(value, row);
            var projected = Expression.Call(SelectMethod.MakeGenericMethod(field.Owner.ClrType, value.Type), FlowFields.ExtensionRows(field.Owner, entity, sources), Expression.Quote(selector));
            return Expression.Call(FirstOrDefaultMethod.MakeGenericMethod(value.Type), projected);
        }
        if (field.IsFlowFilter)
            throw new ListQueryException($"'{field.Key}' is a FlowFilter field: it filters calculated fields and has no value of its own.");
        if (field.IsComputed && !field.IsSqlCalculated)
            throw new ListQueryException(T("'{0}' is calculated in memory after the rows are read: it cannot be used to filter, sort or add up.", field.Caption) + " (DF0154)");
        if (!field.IsCalculated)
            return Expression.Property(entity, field.Property);
        if (sources is null)
            throw new ListQueryException($"The calculated field '{field.Property.Name}' needs the table sources to be queried.");
        return FlowFields.Build(field, entity, sources, scope);
    }

    private static readonly MethodInfo SelectMethod = typeof(Queryable).GetMethods()
        .Single(m => m.Name == nameof(Queryable.Select) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2);
    private static readonly MethodInfo FirstOrDefaultMethod = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.FirstOrDefault) && m.GetParameters().Length == 1);

    /// <summary>The requested sort order followed by the primary key.</summary>
    public static IQueryable OrderBy(IQueryable source, TableMetadata table, IEnumerable<ListSort> sort, Func<TableMetadata, IQueryable>? sources = null, FlowScope? scope = null)
    {
        var keys = sort.Select(s => (Name: s.Property, Field: JsonPath(table, s.Property) is null ? table.Field(s.Property) : null, s.Descending)).ToList();
        // A query: its declared sort order and grouped columns before the id, which has no meaningful order.
        if (table.Query is { } query)
            foreach (var (field, descending) in QueryExpressions.DefaultOrder(query))
                if (keys.All(k => k.Field != field))
                    keys.Add((field.Key, field, descending));
        foreach (var key in table.PrimaryKey)
        {
            if (keys.All(k => k.Field != key))
                keys.Add((key.Key, key, false));
        }

        var first = true;
        var inMemory = source.Provider is EnumerableQuery;
        foreach (var (name, _, descending) in keys)
        {
            var order = (first, descending) switch
            {
                (true, false) => nameof(Queryable.OrderBy),
                (true, true) => nameof(Queryable.OrderByDescending),
                (false, false) => nameof(Queryable.ThenBy),
                (false, true) => nameof(Queryable.ThenByDescending),
            };
            var parameter = Expression.Parameter(table.ClrType, "e");
            var (value, _) = Target(table, name, parameter, sources, scope, inMemory);
            var selector = Expression.Lambda(value, parameter);
            var method = typeof(Queryable).GetMethods().Single(m => m.Name == order && m.GetParameters().Length == 2)
                .MakeGenericMethod(table.ClrType, value.Type);
            source = source.Provider.CreateQuery(Expression.Call(method, source.Expression, Expression.Quote(selector)));
            first = false;
        }
        return source;
    }

    /// <summary>Filter "field <paramref name="field"/> is one of these values", to act on a selection.</summary>
    public static ListFilter AnyOf(FieldMetadata field, IEnumerable<object> values) => new(field.Key, ListOperator.In, values.ToArray());

    public static Task<int> CountAsync(IQueryable source, CancellationToken cancellationToken = default)
        => (Task<int>)typeof(EntityFrameworkQueryableExtensions).GetMethods()
            .Single(m => m.Name == nameof(EntityFrameworkQueryableExtensions.CountAsync) && m.GetParameters().Length == 2)
            .MakeGenericMethod(source.ElementType).Invoke(null, [source, cancellationToken])!;

    /// <summary>
    /// Like <see cref="ToListAsync(IQueryable, CancellationToken)"/>, but without exceeding <paramref name="max"/> rows: if there
    /// are more, throws with <c>DF0384</c> instead of loading them.
    /// </summary>
    public static async Task<IReadOnlyList<TableEntity>> ToListAsync(IQueryable source, int max, CancellationToken cancellationToken = default)
    {
        var take = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.Take) && m.GetParameters()[1].ParameterType == typeof(int))
            .MakeGenericMethod(source.ElementType);
        var rows = await ToListAsync((IQueryable)take.Invoke(null, [source, max + 1])!, cancellationToken);
        if (rows.Count > max)
            throw new TooManyRowsException(max);
        return rows;
    }

    public static async Task<IReadOnlyList<TableEntity>> ToListAsync(IQueryable source, CancellationToken cancellationToken = default)
    {
        var task = (Task)typeof(EntityFrameworkQueryableExtensions).GetMethods()
            .Single(m => m.Name == nameof(EntityFrameworkQueryableExtensions.ToListAsync) && m.GetParameters().Length == 2)
            .MakeGenericMethod(source.ElementType).Invoke(null, [source, cancellationToken])!;
        await task;
        var items = (IEnumerable)task.GetType().GetProperty(nameof(Task<object>.Result))!.GetValue(task)!;
        return [.. items.Cast<TableEntity>()];
    }

    /// <summary>Expression <c>e =&gt; e.Field</c> with the value as <c>object</c>, for UI columns that do not know the type.</summary>
    public static Expression<Func<TableEntity, object?>> Accessor(TableMetadata table, FieldMetadata field)
    {
        var parameter = Expression.Parameter(typeof(TableEntity), "e");
        // A page variable is read from the values the page calculated for the row.
        if (field.IsVariable)
            return Expression.Lambda<Func<TableEntity, object?>>(Expression.Call(Expression.Constant(field), typeof(FieldMetadata).GetMethod(nameof(FieldMetadata.GetValue))!, parameter), parameter);
        // A table extension field is read from the companion row attached to the row (already loaded by the table service).
        Expression owner = field.IsExtensionField
            ? Expression.Convert(Expression.Call(parameter, typeof(TableEntity).GetMethod(nameof(TableEntity.Extension), [typeof(Type)])!, Expression.Constant(field.Owner.ClrType)), field.Owner.ClrType)
            : Expression.Convert(parameter, table.ClrType);
        var value = Expression.Property(owner, field.Property);
        return Expression.Lambda<Func<TableEntity, object?>>(Expression.Convert(value, typeof(object)), parameter);
    }

    private static IQueryable Call(IQueryable source, MethodInfo definition, Expression argument)
        => source.Provider.CreateQuery(Expression.Call(definition.MakeGenericMethod(source.ElementType), source.Expression, argument));

    private static readonly MethodInfo WhereMethod = typeof(Queryable).GetMethods()
        .Single(m => m.Name == nameof(Queryable.Where) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2);
    private static readonly MethodInfo SkipMethod = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.Skip) && m.GetParameters()[1].ParameterType == typeof(int));
    private static readonly MethodInfo TakeMethod = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.Take) && m.GetParameters()[1].ParameterType == typeof(int));

    // ---- Predicates ----

    private static LambdaExpression Predicate(TableMetadata table, ListFilter filter, DateTimeOffset now, bool inMemory, Func<TableMetadata, IQueryable>? sources, FlowScope? scope)
    {
        var parameter = Expression.Parameter(table.ClrType, "e");
        var (value, type) = Target(table, filter.Property, parameter, sources, scope, inMemory);
        var values = JsonPath(table, filter.Property) is null ? table.FindField(filter.Property)?.Enum : null;
        return Expression.Lambda(Condition(value, type, filter, now, inMemory, values), parameter);
    }

    /// <summary>
    /// The value to filter or sort by and its type: the field or, with a <c>Field/key/subkey</c> path on a
    /// <c>jsonb</c> field, the text of that key (<c>field #&gt;&gt; '{key,subkey}'</c> in PostgreSQL; null if missing).
    /// </summary>
    public static (Expression Value, Type Type) Target(TableMetadata table, string name, Expression entity, Func<TableMetadata, IQueryable>? sources, FlowScope? scope = null, bool inMemory = false)
    {
        if (JsonPath(table, name) is not { } path)
        {
            var field = table.Field(name);
            if (field.IsJson)
                throw new ListQueryException(T("Filter or sort '{0}' by one of its keys: {0}/key.", field.Key));
            return (ValueOf(table, field, entity, sources, scope), field.ClrType);
        }
        var document = ValueOf(table, path.Field, entity, sources, scope);
        if (inMemory)
            return (Expression.Call(JsonTextMethod, document, Expression.Constant(path.Keys)), typeof(string));
        // RootElement.GetProperty(…)….GetString(): Npgsql translates it to jsonb operators.
        Expression element = Expression.Property(document, nameof(System.Text.Json.JsonDocument.RootElement));
        foreach (var key in path.Keys)
            element = Expression.Call(element, GetPropertyMethod, Expression.Constant(key));
        return (Expression.Call(element, GetStringMethod), typeof(string));
    }

    /// <summary>The <c>jsonb</c> field and the keys of a <c>Field/key/subkey</c> path, or null if the name is not a path.</summary>
    public static (FieldMetadata Field, string[] Keys)? JsonPath(TableMetadata table, string name)
    {
        var slash = name.IndexOf('/');
        if (slash <= 0) return null;
        var field = table.FindField(name[..slash]) ?? throw new ListQueryException(T("'{0}' is not a field.", name[..slash]));
        var keys = name[(slash + 1)..].Split('/');
        if (!field.IsJson || keys.Any(string.IsNullOrEmpty))
            throw new ListQueryException(T("'{0}' is not a path in a JSON field (Field/key/subkey).", name));
        return (field, keys);
    }

    /// <summary>The text of a document key, like PostgreSQL <c>#&gt;&gt;</c>: null if missing; a number or object, its JSON.</summary>
    public static string? JsonText(System.Text.Json.JsonDocument? document, string[] keys)
    {
        if (document is null) return null;
        var element = document.RootElement;
        foreach (var key in keys)
            if (element.ValueKind != System.Text.Json.JsonValueKind.Object || !element.TryGetProperty(key, out element))
                return null;
        return element.ValueKind switch
        {
            System.Text.Json.JsonValueKind.Null => null,
            System.Text.Json.JsonValueKind.String => element.GetString(),
            _ => element.GetRawText(),
        };
    }

    private static readonly MethodInfo JsonTextMethod = typeof(TableQuery).GetMethod(nameof(JsonText))!;
    private static readonly MethodInfo GetPropertyMethod = typeof(System.Text.Json.JsonElement).GetMethod(nameof(System.Text.Json.JsonElement.GetProperty), [typeof(string)])!;
    private static readonly MethodInfo GetStringMethod = typeof(System.Text.Json.JsonElement).GetMethod(nameof(System.Text.Json.JsonElement.GetString))!;

    /// <summary>
    /// The filter condition on <paramref name="value"/> (a property, a subquery…) of type <paramref name="type"/>.
    /// A <see cref="ListOperator.Matches"/> filter is parsed with filter syntax and combined with OR, AND and NOT.
    /// </summary>
    /// <remarks><paramref name="values"/> are the enum values in the environment (<see cref="FieldMetadata.Enum"/>): an
    /// <see cref="ExtensibleEnum{T}"/> is also filtered by the values installed extensions add.</remarks>
    public static Expression Condition(Expression value, Type type, ListFilter filter, DateTimeOffset now, bool inMemory = false, EnumMetadata? values = null)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (filter.Operator == ListOperator.Matches)
        {
            FilterNode? node;
            try
            {
                node = FilterExpression.Parse(filter.Value?.ToString(), underlying, values, now);
            }
            catch (FilterSyntaxException e)
            {
                throw new ListQueryException(T("The filter '{0}' on {1} is not valid: {2}", filter.Value, filter.Property, e.Message));
            }
            return node is null ? Expression.Constant(true) : Node(value, underlying, filter.Property, node, now, inMemory, values);
        }
        if (underlying == typeof(string))
            return Text(value, filter, inMemory);
        if (underlying == typeof(bool))
            return Boolean(value, filter);
        if (EnumMetadata.IsEnum(underlying) || underlying == typeof(Guid))
            return Choice(value, filter, underlying, values);
        if (underlying == typeof(DateOnly) || underlying == typeof(DateTime) || underlying == typeof(DateTimeOffset))
            return Date(value, filter, underlying, now);
        if (IsNumeric(underlying) || underlying == typeof(TimeOnly))
            return Comparable(value, filter, underlying);
        throw new ListQueryException(T("The field '{0}' cannot be filtered.", filter.Property));
    }

    private static Expression Node(Expression value, Type underlying, string property, FilterNode node, DateTimeOffset now, bool inMemory, EnumMetadata? values) => node switch
    {
        FilterAny any => any.Items.Select(i => Node(value, underlying, property, i, now, inMemory, values)).Aggregate(Expression.OrElse),
        FilterAll all => all.Items.Select(i => Node(value, underlying, property, i, now, inMemory, values)).Aggregate(Expression.AndAlso),
        // "<>a*" lets empty values through (in SQL, NOT of a NULL is not true).
        FilterNot not => Expression.OrElse(IsNull(value), Expression.Not(Node(value, underlying, property, not.Item, now, inMemory, values))),
        FilterTerm term => Condition(value, underlying, Leaf(property, term), now, inMemory, values),
        _ => throw new ListQueryException($"Unknown filter part {node.GetType().Name}."),
    };

    /// <summary>A simple condition of the expression as a column filter.</summary>
    private static ListFilter Leaf(string property, FilterTerm term) => term.Comparison switch
    {
        FilterComparison.Equal => new(property, ListOperator.Equals, term.Value),
        FilterComparison.NotEqual => new(property, ListOperator.NotEquals, term.Value),
        FilterComparison.Less => new(property, ListOperator.LessThan, term.Value),
        FilterComparison.LessOrEqual => new(property, ListOperator.LessOrEqual, term.Value),
        FilterComparison.Greater => new(property, ListOperator.GreaterThan, term.Value),
        FilterComparison.GreaterOrEqual => new(property, ListOperator.GreaterOrEqual, term.Value),
        FilterComparison.Range => new(property, ListOperator.Between, term.Value, term.ValueEnd),
        FilterComparison.Empty => new(property, ListOperator.IsEmpty),
        FilterComparison.NotEmpty => new(property, ListOperator.IsNotEmpty),
        FilterComparison.Like => new(property, ListOperator.Like, term.Value),
        _ => throw new ListQueryException($"Unknown comparison {term.Comparison}."),
    };

    private static bool IsNumeric(Type type) =>
        type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(decimal) || type == typeof(double) || type == typeof(float);

    private static Expression Text(Expression value, ListFilter filter, bool inMemory)
    {
        var isNull = Expression.Equal(value, Expression.Constant(null, typeof(string)));
        var isEmpty = Expression.OrElse(isNull, Expression.Equal(value, Expression.Constant(string.Empty)));
        switch (filter.Operator)
        {
            case ListOperator.IsEmpty: return isEmpty;
            case ListOperator.IsNotEmpty: return Expression.Not(isEmpty);
            case ListOperator.In: return InList(value, Values(filter).Select(v => (object)v.ToString()!), typeof(string));
            case ListOperator.NotIn: return Expression.Not(InList(value, Values(filter).Select(v => (object)v.ToString()!), typeof(string)));
        }

        var text = filter.Value?.ToString() ?? string.Empty;
        if (text.Length == 0)
            return Expression.Constant(true);

        Expression Match(string pattern, MethodInfo memoryMethod)
        {
            if (!inMemory)
                return Expression.Call(ILike, Expression.Constant(EF.Functions), value, Constant(pattern, typeof(string)), Expression.Constant(@"\"));
            var notNull = Expression.Not(isNull);
            return Expression.AndAlso(notNull, Expression.Call(value, memoryMethod, Constant(text, typeof(string)), Expression.Constant(StringComparison.OrdinalIgnoreCase)));
        }

        var escaped = text.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
        Expression Compare(ExpressionType comparison, object? bound)
            => Expression.MakeBinary(comparison, Expression.Call(StringCompare, value, Constant(bound?.ToString() ?? string.Empty, typeof(string))), Expression.Constant(0));
        return filter.Operator switch
        {
            ListOperator.Like when inMemory => Expression.AndAlso(Expression.Not(isNull), Expression.Call(WildcardMatch, value, Expression.Constant(Wildcards.ToRegex(text)))),
            ListOperator.Like => Expression.Call(ILike, Expression.Constant(EF.Functions), value, Constant(Wildcards.ToLike(text), typeof(string)), Expression.Constant(@"\")),
            ListOperator.GreaterThan => Expression.AndAlso(Expression.Not(isNull), Compare(ExpressionType.GreaterThan, filter.Value)),
            ListOperator.GreaterOrEqual => Expression.AndAlso(Expression.Not(isNull), Compare(ExpressionType.GreaterThanOrEqual, filter.Value)),
            ListOperator.LessThan => Expression.OrElse(isNull, Compare(ExpressionType.LessThan, filter.Value)),
            ListOperator.LessOrEqual => Expression.OrElse(isNull, Compare(ExpressionType.LessThanOrEqual, filter.Value)),
            ListOperator.Between => Expression.AndAlso(Expression.Not(isNull), Expression.AndAlso(Compare(ExpressionType.GreaterThanOrEqual, filter.Value), Compare(ExpressionType.LessThanOrEqual, filter.ValueEnd))),
            ListOperator.Contains => Match("%" + escaped + "%", StringContains),
            ListOperator.NotContains => Expression.OrElse(isNull, Expression.Not(Match("%" + escaped + "%", StringContains))),
            ListOperator.StartsWith => Match(escaped + "%", StringStartsWith),
            ListOperator.EndsWith => Match("%" + escaped, StringEndsWith),
            ListOperator.Equals => Match(escaped, StringEquals),
            ListOperator.NotEquals => Expression.OrElse(isNull, Expression.Not(Match(escaped, StringEquals))),
            _ => throw new ListQueryException(T("Text cannot be filtered with '{0}'.", filter.Operator)),
        };
    }

    private static Expression Boolean(Expression value, ListFilter filter)
    {
        var isTrue = Expression.Equal(value, Constant(true, value.Type));
        return filter.Operator switch
        {
            ListOperator.IsTrue => isTrue,
            ListOperator.IsFalse => Expression.Not(isTrue),
            ListOperator.Equals => Expression.Equal(value, Constant(Convert(filter.Value, typeof(bool)), value.Type)),
            ListOperator.NotEquals => Expression.NotEqual(value, Constant(Convert(filter.Value, typeof(bool)), value.Type)),
            ListOperator.IsEmpty => IsNull(value),
            ListOperator.IsNotEmpty => Expression.Not(IsNull(value)),
            _ => throw new ListQueryException(T("A yes/no field cannot be filtered with '{0}'.", filter.Operator)),
        };
    }

    private static Expression Choice(Expression value, ListFilter filter, Type underlying, EnumMetadata? values) => filter.Operator switch
    {
        ListOperator.IsEmpty => IsNull(value),
        ListOperator.IsNotEmpty => Expression.Not(IsNull(value)),
        ListOperator.Equals => Expression.Equal(value, Constant(Convert(filter.Value, underlying, values), value.Type)),
        ListOperator.NotEquals => Expression.NotEqual(value, Constant(Convert(filter.Value, underlying, values), value.Type)),
        ListOperator.In => InList(value, Values(filter).Select(v => Convert(v, underlying, values)!), value.Type),
        ListOperator.NotIn => Expression.Not(InList(value, Values(filter).Select(v => Convert(v, underlying, values)!), value.Type)),
        _ => throw new ListQueryException(T("A choice field cannot be filtered with '{0}'.", filter.Operator)),
    };

    private static Expression Comparable(Expression value, ListFilter filter, Type underlying)
    {
        Expression Of(object? raw) => Constant(Convert(raw, underlying), value.Type);
        return filter.Operator switch
        {
            ListOperator.IsEmpty => IsNull(value),
            ListOperator.IsNotEmpty => Expression.Not(IsNull(value)),
            ListOperator.Equals => Expression.Equal(value, Of(filter.Value)),
            ListOperator.NotEquals => Expression.NotEqual(value, Of(filter.Value)),
            ListOperator.GreaterThan => Expression.GreaterThan(value, Of(filter.Value)),
            ListOperator.LessThan => Expression.LessThan(value, Of(filter.Value)),
            ListOperator.GreaterOrEqual => Expression.GreaterThanOrEqual(value, Of(filter.Value)),
            ListOperator.LessOrEqual => Expression.LessThanOrEqual(value, Of(filter.Value)),
            ListOperator.Between => Expression.AndAlso(Expression.GreaterThanOrEqual(value, Of(filter.Value)), Expression.LessThanOrEqual(value, Of(filter.ValueEnd))),
            ListOperator.In => InList(value, Values(filter).Select(v => Convert(v, underlying)!), value.Type),
            ListOperator.NotIn => Expression.Not(InList(value, Values(filter).Select(v => Convert(v, underlying)!), value.Type)),
            _ => throw new ListQueryException(T("A number cannot be filtered with '{0}'.", filter.Operator)),
        };
    }

    // ---- Dates: all in UTC; a day is [00:00, 24:00) of that day. ----

    private static Expression Date(Expression value, ListFilter filter, Type underlying, DateTimeOffset now)
    {
        // On a date-only column, a bound with a time covers the whole day.
        Expression From(DateTime start) => Expression.GreaterThanOrEqual(value, Bound(start.Date == start || underlying != typeof(DateOnly) ? start : start.Date, underlying, value.Type));
        Expression Before(DateTime end) => Expression.LessThan(value, Bound(end.Date == end || underlying != typeof(DateOnly) ? end : end.Date.AddDays(1), underlying, value.Type));
        Expression Range((DateTime Start, DateTime End) span) => Expression.AndAlso(From(span.Start), Before(span.End));
        var today = now.UtcDateTime.Date;

        switch (filter.Operator)
        {
            case ListOperator.IsEmpty: return IsNull(value);
            case ListOperator.IsNotEmpty: return Expression.Not(IsNull(value));
            case ListOperator.Equals: return Range(Span(filter.Value, underlying));
            case ListOperator.NotEquals: return Expression.Not(Range(Span(filter.Value, underlying)));
            case ListOperator.GreaterThan: return From(Span(filter.Value, underlying).End);
            case ListOperator.GreaterOrEqual: return From(Span(filter.Value, underlying).Start);
            case ListOperator.LessThan: return Before(Span(filter.Value, underlying).Start);
            case ListOperator.LessOrEqual: return Before(Span(filter.Value, underlying).End);
            case ListOperator.Between: return Expression.AndAlso(From(Span(filter.Value, underlying).Start), Before(Span(filter.ValueEnd, underlying).End));
            case ListOperator.DateIs: return Range(Preset(filter.Value, today));
            case ListOperator.DateIsNot: return Expression.Not(Range(Preset(filter.Value, today)));
            case ListOperator.InLast:
            {
                var start = Shift(now.UtcDateTime, filter, -1);
                return Expression.AndAlso(From(start), Before(now.UtcDateTime.AddTicks(1)));
            }
            case ListOperator.InNext:
            {
                var end = Shift(now.UtcDateTime, filter, +1);
                return Expression.AndAlso(From(now.UtcDateTime), Before(end.AddTicks(1)));
            }
            default: throw new ListQueryException(T("A date cannot be filtered with '{0}'.", filter.Operator));
        }
    }

    /// <summary>A whole day or, if the value has a time, that minute.</summary>
    private static (DateTime Start, DateTime End) Span(object? raw, Type underlying)
    {
        var at = ToDateTime(raw);
        if (underlying == typeof(DateOnly) || at.TimeOfDay == TimeSpan.Zero)
            return (at.Date, at.Date.AddDays(1));
        var minute = new DateTime(at.Year, at.Month, at.Day, at.Hour, at.Minute, 0, DateTimeKind.Utc);
        return (minute, minute.AddMinutes(1));
    }

    private static DateTime Shift(DateTime from, ListFilter filter, int sign)
    {
        var amount = (int)System.Convert.ToDecimal(filter.Value ?? throw new ListQueryException(T("The relative period needs an amount.")), CultureInfo.InvariantCulture) * sign;
        return (filter.ValueEnd?.ToString() ?? "Days") switch
        {
            "Seconds" => from.AddSeconds(amount),
            "Minutes" => from.AddMinutes(amount),
            "Hours" => from.AddHours(amount),
            "Days" => from.AddDays(amount),
            "Weeks" => from.AddDays(7 * amount),
            "Months" => from.AddMonths(amount),
            "Years" => from.AddYears(amount),
            var unit => throw new ListQueryException(T("'{0}' is not a period unit.", unit)),
        };
    }

    private static (DateTime Start, DateTime End) Preset(object? raw, DateTime today)
    {
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var month = new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var quarter = new DateTime(today.Year, (today.Month - 1) / 3 * 3 + 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var year = new DateTime(today.Year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        return (raw?.ToString() ?? "Today") switch
        {
            "Today" => (today, today.AddDays(1)),
            "Yesterday" => (today.AddDays(-1), today),
            "Tomorrow" => (today.AddDays(1), today.AddDays(2)),
            "ThisWeek" => (monday, monday.AddDays(7)),
            "LastWeek" => (monday.AddDays(-7), monday),
            "NextWeek" => (monday.AddDays(7), monday.AddDays(14)),
            "ThisMonth" => (month, month.AddMonths(1)),
            "LastMonth" => (month.AddMonths(-1), month),
            "NextMonth" => (month.AddMonths(1), month.AddMonths(2)),
            "ThisQuarter" => (quarter, quarter.AddMonths(3)),
            "LastQuarter" => (quarter.AddMonths(-3), quarter),
            "ThisYear" => (year, year.AddYears(1)),
            "LastYear" => (year.AddYears(-1), year),
            var preset => throw new ListQueryException(T("'{0}' is not a date period.", preset)),
        };
    }

    private static Expression Bound(DateTime utc, Type underlying, Type columnType)
    {
        object bound = underlying == typeof(DateOnly) ? DateOnly.FromDateTime(utc)
            : underlying == typeof(DateTime) ? DateTime.SpecifyKind(utc, DateTimeKind.Utc)
            : new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
        return Constant(bound, columnType);
    }

    private static DateTime ToDateTime(object? raw) => raw switch
    {
        DateTime at => DateTime.SpecifyKind(at, DateTimeKind.Utc),
        DateTimeOffset at => at.UtcDateTime,
        DateOnly day => day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
        string text when DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at) => at,
        _ => throw new ListQueryException(T("'{0}' is not a date.", raw)),
    };

    // ---- Values ----

    /// <summary>Converts what the UI sends (text, double, DateTime, bool, list) to the field type.</summary>
    public static object? Convert(object? raw, Type type) => Convert(raw, type, null);

    /// <summary>
    /// Like <see cref="Convert(object?, Type)"/>, with the enum values in the environment: an <see cref="ExtensibleEnum{T}"/>
    /// is read by name, caption or ordinal, including values installed extensions add.
    /// </summary>
    public static object? Convert(object? raw, Type type, EnumMetadata? values)
    {
        var target = Nullable.GetUnderlyingType(type) ?? type;
        if (raw is null)
            return null;
        if (target.IsInstanceOfType(raw))
            return raw;
        try
        {
            if (target == typeof(string)) return raw is System.Text.Json.JsonDocument json ? json.RootElement.GetRawText() : System.Convert.ToString(raw, CultureInfo.InvariantCulture);
            if (target == typeof(System.Text.Json.JsonDocument)) return System.Text.Json.JsonDocument.Parse(raw.ToString()!);
            if (target == typeof(bool)) return raw is string b ? bool.Parse(b) : System.Convert.ToBoolean(raw, CultureInfo.InvariantCulture);
            if (target.IsEnum) return raw is string e ? Enum.Parse(target, e, ignoreCase: true) : Enum.ToObject(target, raw);
            if (ExtensibleEnums.IsExtensible(target))
            {
                var enumeration = values ?? EnumMetadata.Of(target);
                return raw is string text
                    ? enumeration.Parse(text) ?? throw new ArgumentException(text)
                    : enumeration.FromOrdinal(System.Convert.ToInt64(raw, CultureInfo.InvariantCulture));
            }
            if (target == typeof(Guid)) return Guid.Parse(raw.ToString()!);
            if (target == typeof(DateOnly)) return raw is DateTime dt ? DateOnly.FromDateTime(dt) : DateOnly.Parse(raw.ToString()!, CultureInfo.InvariantCulture);
            if (target == typeof(TimeOnly)) return raw is DateTime tt ? TimeOnly.FromDateTime(tt) : TimeOnly.Parse(raw.ToString()!, CultureInfo.InvariantCulture);
            if (target == typeof(DateTime)) return ToDateTime(raw);
            if (target == typeof(DateTimeOffset)) return new DateTimeOffset(ToDateTime(raw));
            if (IsNumeric(target))
            {
                var number = raw is string n ? decimal.Parse(n, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture) : System.Convert.ToDecimal(raw, CultureInfo.InvariantCulture);
                return System.Convert.ChangeType(number, target, CultureInfo.InvariantCulture);
            }
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or InvalidCastException or System.Text.Json.JsonException)
        {
            throw new ListQueryException(T("'{0}' is not a valid value for the field.", raw));
        }
        throw new ListQueryException(T("Values of type {0} cannot be filtered.", target.Name));
    }

    private static IEnumerable<object> Values(ListFilter filter) => filter.Value switch
    {
        null => [],
        string one => [one],
        IEnumerable list => list.Cast<object?>().OfType<object>(),
        var one => [one],
    };

    private static Expression InList(Expression value, IEnumerable<object> items, Type elementType)
    {
        var list = items.ToList();
        var array = Array.CreateInstance(elementType, list.Count);
        for (var i = 0; i < list.Count; i++)
            array.SetValue(list[i], i);
        var contains = typeof(Enumerable).GetMethods().Single(m => m.Name == nameof(Enumerable.Contains) && m.GetParameters().Length == 2).MakeGenericMethod(elementType);
        return Expression.Call(contains, Constant(array, array.GetType()), value);
    }

    private static Expression IsNull(Expression value)
        => !value.Type.IsValueType || Nullable.GetUnderlyingType(value.Type) is not null
            ? Expression.Equal(value, Expression.Constant(null, value.Type))
            : Expression.Constant(false);

    /// <summary>A value as a parameter (an object property), so EF Core sends it parameterized and not inline in the SQL.</summary>
    public static Expression Parameter(object? value, Type type) => Constant(value, type);

    private static Expression Constant(object? value, Type type)
    {
        var box = Activator.CreateInstance(typeof(Box<>).MakeGenericType(type), value)!;
        return Expression.Property(Expression.Constant(box), nameof(Box<object>.Value));
    }

    private sealed class Box<T>(T value)
    {
        public T Value { get; } = value;
    }

    private static readonly MethodInfo ILike = typeof(NpgsqlDbFunctionsExtensions).GetMethod(nameof(NpgsqlDbFunctionsExtensions.ILike), [typeof(DbFunctions), typeof(string), typeof(string), typeof(string)])!;
    private static readonly MethodInfo StringContains = typeof(string).GetMethod(nameof(string.Contains), [typeof(string), typeof(StringComparison)])!;
    private static readonly MethodInfo StringStartsWith = typeof(string).GetMethod(nameof(string.StartsWith), [typeof(string), typeof(StringComparison)])!;
    private static readonly MethodInfo StringEndsWith = typeof(string).GetMethod(nameof(string.EndsWith), [typeof(string), typeof(StringComparison)])!;
    private static readonly MethodInfo StringCompare = typeof(string).GetMethod(nameof(string.Compare), [typeof(string), typeof(string)])!;
    private static readonly MethodInfo WildcardMatch = typeof(Wildcards).GetMethod(nameof(Wildcards.IsMatch))!;
    private static readonly MethodInfo StringEquals = typeof(string).GetMethod(nameof(string.Equals), [typeof(string), typeof(StringComparison)])!;
}

/// <summary>A bulk operation affecting more rows than it allows at once (<c>DF0384</c>).</summary>
public sealed class TooManyRowsException(int max)
    : PlatformException(T("This would change more than {0} rows at once. Narrow the filter and repeat it in parts. ({1})", max, HardeningErrors.TooManyRows))
{
    public int Max { get; } = max;
}
