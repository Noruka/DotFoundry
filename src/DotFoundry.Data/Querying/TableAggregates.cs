using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using DotFoundry.Metadata;
using DotFoundry.Pages;

namespace DotFoundry.Data.Querying;

/// <summary>A chart group: the value of the grouping field, its row count and the requested sum.</summary>
public sealed record GroupResult(object? Key, int Count, decimal Sum);

/// <summary>A chart group with series: the group value (or the period index), the series value (null without series), the count and the sum.</summary>
public sealed record TwoWayResult(object? First, object? Second, int Count, decimal Sum);

/// <summary>A two-value group key (EF Core groups by an object with properties, like an anonymous type).</summary>
public sealed class GroupKey<TFirst, TSecond>
{
    public TFirst First { get; set; } = default!;
    public TSecond Second { get; set; } = default!;
}

/// <summary>
/// Generic aggregates over a table known by its metadata, for Role Center widgets: sum a field and group
/// by another, counting or summing. Like <see cref="TableQuery"/>, it builds the expressions at run time so
/// EF Core translates them to SQL; nothing is loaded into memory.
/// </summary>
public static class TableAggregates
{
    /// <summary>Sum of a numeric field over the rows of <paramref name="source"/> (already filtered), or 0 if there are none.</summary>
    public static async Task<decimal> SumAsync(IQueryable source, TableMetadata table, FieldMetadata field, CancellationToken cancellationToken = default)
    {
        var parameter = Expression.Parameter(table.ClrType, "e");
        var selector = Expression.Lambda(AsDecimal(Expression.Property(parameter, field.Property)), parameter);
        var select = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.Select) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2)
            .MakeGenericMethod(table.ClrType, typeof(decimal));
        var values = (IQueryable<decimal>)source.Provider.CreateQuery(Expression.Call(select, source.Expression, Expression.Quote(selector)));
        return await values.SumAsync(cancellationToken);
    }

    /// <summary>The rows of <paramref name="source"/> grouped by <paramref name="groupBy"/>, with the count and the sum of <paramref name="value"/> (0 if nothing is summed).</summary>
    public static async Task<IReadOnlyList<GroupResult>> GroupAsync(IQueryable source, TableMetadata table, FieldMetadata groupBy, FieldMetadata? value, CancellationToken cancellationToken = default)
    {
        var entity = table.ClrType;
        var keyType = groupBy.ClrType;
        var parameter = Expression.Parameter(entity, "e");
        var keySelector = Expression.Lambda(Expression.Property(parameter, groupBy.Property), parameter);
        var groupByMethod = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.GroupBy) && m.GetParameters().Length == 2 && m.GetGenericArguments().Length == 2)
            .MakeGenericMethod(entity, keyType);
        var groups = source.Provider.CreateQuery(Expression.Call(groupByMethod, source.Expression, Expression.Quote(keySelector)));

        var groupingType = typeof(IGrouping<,>).MakeGenericType(keyType, entity);
        var group = Expression.Parameter(groupingType, "g");
        var key = Expression.Convert(Expression.Property(group, nameof(IGrouping<object, object>.Key)), typeof(object));
        var count = Expression.Call(typeof(Enumerable).GetMethods().Single(m => m.Name == nameof(Enumerable.Count) && m.GetParameters().Length == 1).MakeGenericMethod(entity), group);
        Expression sum;
        if (value is null)
        {
            sum = Expression.Constant(0m);
        }
        else
        {
            var row = Expression.Parameter(entity, "r");
            var valueSelector = Expression.Lambda(AsDecimal(Expression.Property(row, value.Property)), row);
            var sumMethod = typeof(Enumerable).GetMethods()
                .Single(m => m.Name == nameof(Enumerable.Sum) && m.GetParameters().Length == 2 && m.ReturnType == typeof(decimal) && m.GetParameters()[1].ParameterType.GetGenericArguments()[1] == typeof(decimal))
                .MakeGenericMethod(entity);
            sum = Expression.Call(sumMethod, group, valueSelector);
        }
        var constructor = typeof(GroupResult).GetConstructor([typeof(object), typeof(int), typeof(decimal)])!;
        var projection = Expression.Lambda(Expression.New(constructor, key, count, sum), group);
        var select = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.Select) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2)
            .MakeGenericMethod(groupingType, typeof(GroupResult));
        var results = (IQueryable<GroupResult>)groups.Provider.CreateQuery(Expression.Call(select, groups.Expression, Expression.Quote(projection)));
        return await results.ToListAsync(cancellationToken);
    }

    /// <summary>
    /// The total of a numeric field over the rows of <paramref name="source"/> (already filtered), for a list's totals
    /// bar: sum, average, minimum or maximum. The field is read with <see cref="TableQuery.ValueOf"/>, so a FlowField or a
    /// table extension field also works (with <paramref name="sources"/>). With no rows, the sum is 0 and the rest null.
    /// </summary>
    public static async Task<decimal?> TotalAsync(IQueryable source, TableMetadata table, FieldMetadata field, DotFoundry.Pages.TotalKind kind,
        Func<TableMetadata, IQueryable>? sources, FlowScope? scope = null, CancellationToken cancellationToken = default)
    {
        var parameter = Expression.Parameter(table.ClrType, "e");
        var value = TableQuery.ValueOf(table, field, parameter, sources, scope);
        var nullable = value.Type == typeof(decimal?) ? value : Expression.Convert(value, typeof(decimal?));
        var selector = Expression.Lambda(nullable, parameter);
        var select = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.Select) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2)
            .MakeGenericMethod(table.ClrType, typeof(decimal?));
        var values = (IQueryable<decimal?>)source.Provider.CreateQuery(Expression.Call(select, source.Expression, Expression.Quote(selector)));
        if (source.Provider is not IAsyncQueryProvider)
        {
            // A virtual table: the rows are already in memory.
            return kind switch
            {
                DotFoundry.Pages.TotalKind.Sum => values.Sum() ?? 0m,
                DotFoundry.Pages.TotalKind.Average => values.Average(),
                DotFoundry.Pages.TotalKind.Min => values.Min(),
                _ => values.Max(),
            };
        }
        return kind switch
        {
            DotFoundry.Pages.TotalKind.Sum => await values.SumAsync(cancellationToken) ?? 0m,
            DotFoundry.Pages.TotalKind.Average => await values.AverageAsync(cancellationToken),
            DotFoundry.Pages.TotalKind.Min => await values.MinAsync(cancellationToken),
            _ => await values.MaxAsync(cancellationToken),
        };
    }

    /// <summary>The rows whose date <paramref name="date"/> falls in the period's <c>[Start, End)</c> range.</summary>
    public static IQueryable Within(IQueryable source, TableMetadata table, FieldMetadata date, WidgetPeriod period, Func<TableMetadata, IQueryable>? sources)
    {
        if (period.IsAll)
            return source;
        var parameter = Expression.Parameter(table.ClrType, "e");
        var value = TableQuery.ValueOf(table, date, parameter, sources);
        var predicate = Expression.AndAlso(
            Expression.GreaterThanOrEqual(value, Boundary(value.Type, period, start: true)),
            Expression.LessThan(value, Boundary(value.Type, period, start: false)));
        return Where(source, table, Expression.Lambda(predicate, parameter));
    }

    /// <summary>
    /// The rows grouped by the period of <paramref name="date"/> they fall in (<paramref name="periods"/>, consecutive
    /// and ordered) and, if requested, by <paramref name="series"/>: count and sum of <paramref name="value"/> in each. Each
    /// row's period is a <c>CASE</c> over the boundaries already computed in the user's zone, so the split is
    /// exact without PostgreSQL date functions. Only groups with rows are returned; <see cref="TwoWayResult.First"/> is the
    /// period index.
    /// </summary>
    public static Task<IReadOnlyList<TwoWayResult>> PeriodsAsync(IQueryable source, TableMetadata table, FieldMetadata date, IReadOnlyList<WidgetPeriod> periods,
        FieldMetadata? series, FieldMetadata? value, Func<TableMetadata, IQueryable>? sources, CancellationToken cancellationToken = default)
    {
        if (periods.Count == 0)
            return Task.FromResult<IReadOnlyList<TwoWayResult>>([]);
        var whole = new WidgetPeriod(periods[0].Start, periods[^1].End, periods[0].StartDate, periods[^1].EndDate, periods[0].Kind);
        source = Within(source, table, date, whole, sources);
        return GroupTwoWaysAsync(source, table, e =>
        {
            var dateValue = TableQuery.ValueOf(table, date, e, sources);
            Expression bucket = Expression.Constant(periods.Count - 1);
            for (var i = periods.Count - 2; i >= 0; i--)
                bucket = Expression.Condition(Expression.LessThan(dateValue, Boundary(dateValue.Type, periods[i], start: false)), Expression.Constant(i), bucket);
            return bucket;
        }, series is null ? null : e => TableQuery.ValueOf(table, series, e, sources), value, sources, cancellationToken);
    }

    /// <summary>The rows grouped by <paramref name="groupBy"/> and, if requested, by <paramref name="series"/>, with count and sum.</summary>
    public static Task<IReadOnlyList<TwoWayResult>> GroupAsync(IQueryable source, TableMetadata table, FieldMetadata groupBy, FieldMetadata? series, FieldMetadata? value,
        Func<TableMetadata, IQueryable>? sources, CancellationToken cancellationToken = default)
        => GroupTwoWaysAsync(source, table, e => TableQuery.ValueOf(table, groupBy, e, sources), series is null ? null : e => TableQuery.ValueOf(table, series, e, sources), value, sources, cancellationToken);

    private static async Task<IReadOnlyList<TwoWayResult>> GroupTwoWaysAsync(IQueryable source, TableMetadata table, Func<Expression, Expression> first, Func<Expression, Expression>? second,
        FieldMetadata? value, Func<TableMetadata, IQueryable>? sources, CancellationToken cancellationToken)
    {
        var entity = table.ClrType;
        var parameter = Expression.Parameter(entity, "e");
        var firstValue = first(parameter);
        var secondValue = second?.Invoke(parameter) ?? Expression.Constant(0);
        // EF Core groups by an object with properties (like an anonymous type); the second value is 0 without series.
        var keyType = typeof(GroupKey<,>).MakeGenericType(firstValue.Type, secondValue.Type);
        var keyBody = Expression.MemberInit(Expression.New(keyType),
            Expression.Bind(keyType.GetProperty("First")!, firstValue),
            Expression.Bind(keyType.GetProperty("Second")!, secondValue));
        var groupByMethod = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.GroupBy) && m.GetParameters().Length == 2 && m.GetGenericArguments().Length == 2)
            .MakeGenericMethod(entity, keyType);
        var groups = source.Provider.CreateQuery(Expression.Call(groupByMethod, source.Expression, Expression.Quote(Expression.Lambda(keyBody, parameter))));

        var groupingType = typeof(IGrouping<,>).MakeGenericType(keyType, entity);
        var group = Expression.Parameter(groupingType, "g");
        var key = Expression.Property(group, nameof(IGrouping<object, object>.Key));
        var count = Expression.Call(typeof(Enumerable).GetMethods().Single(m => m.Name == nameof(Enumerable.Count) && m.GetParameters().Length == 1).MakeGenericMethod(entity), group);
        Expression sum = Expression.Constant(0m);
        if (value is not null)
        {
            var row = Expression.Parameter(entity, "r");
            var valueSelector = Expression.Lambda(AsDecimal(TableQuery.ValueOf(table, value, row, sources)), row);
            var sumMethod = typeof(Enumerable).GetMethods()
                .Single(m => m.Name == nameof(Enumerable.Sum) && m.GetParameters().Length == 2 && m.ReturnType == typeof(decimal) && m.GetParameters()[1].ParameterType.GetGenericArguments()[1] == typeof(decimal))
                .MakeGenericMethod(entity);
            sum = Expression.Call(sumMethod, group, valueSelector);
        }
        var constructor = typeof(TwoWayResult).GetConstructor([typeof(object), typeof(object), typeof(int), typeof(decimal)])!;
        var projection = Expression.Lambda(Expression.New(constructor,
            Expression.Convert(Expression.Property(key, "First"), typeof(object)),
            second is null ? Expression.Constant(null, typeof(object)) : Expression.Convert(Expression.Property(key, "Second"), typeof(object)),
            count, sum), group);
        var select = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.Select) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2)
            .MakeGenericMethod(groupingType, typeof(TwoWayResult));
        var results = (IQueryable<TwoWayResult>)groups.Provider.CreateQuery(Expression.Call(select, groups.Expression, Expression.Quote(projection)));
        return source.Provider is IAsyncQueryProvider ? await results.ToListAsync(cancellationToken) : [.. results];
    }

    /// <summary>The period boundary as a constant of the date's type: <c>DateOnly</c>, UTC <c>DateTime</c> or <c>DateTimeOffset</c>.</summary>
    private static Expression Boundary(Type type, WidgetPeriod period, bool start)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        object value;
        if (underlying == typeof(DateOnly))
            value = start ? period.StartDate : period.EndDate;
        else if (underlying == typeof(DateTime))
            value = (start ? period.Start : period.End).UtcDateTime;
        else if (underlying == typeof(DateTimeOffset))
            value = start ? period.Start : period.End;
        else
            throw new ListQueryException($"A date period needs a date field, not {underlying.Name}.");
        Expression constant = Expression.Constant(value, underlying);
        return underlying == type ? constant : Expression.Convert(constant, type);
    }

    private static IQueryable Where(IQueryable source, TableMetadata table, LambdaExpression predicate)
    {
        var where = typeof(Queryable).GetMethods().First(m => m.Name == nameof(Queryable.Where) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2)
            .MakeGenericMethod(table.ClrType);
        return source.Provider.CreateQuery(Expression.Call(where, source.Expression, Expression.Quote(predicate)));
    }

    /// <summary>The field as <c>decimal</c>, whatever its numeric type; a null value counts as 0.</summary>
    private static Expression AsDecimal(Expression property)
    {
        Expression value = property;
        if (Nullable.GetUnderlyingType(property.Type) is { } underlying)
            value = Expression.Coalesce(property, Expression.Default(underlying));
        return value.Type == typeof(decimal) ? value : Expression.Convert(value, typeof(decimal));
    }

    /// <summary>Whether the field can be summed.</summary>
    public static bool IsSummable(FieldMetadata field)
    {
        var type = Nullable.GetUnderlyingType(field.ClrType) ?? field.ClrType;
        return type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(decimal) || type == typeof(double) || type == typeof(float);
    }
}
