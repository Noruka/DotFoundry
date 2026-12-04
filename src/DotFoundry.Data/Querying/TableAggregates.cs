using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using DotFoundry.Metadata;
using DotFoundry.Pages;

namespace DotFoundry.Data.Querying;

/// <summary>Un grupo de un gráfico: el valor del campo por el que se agrupa, cuántas filas tiene y la suma pedida.</summary>
public sealed record GroupResult(object? Key, int Count, decimal Sum);

/// <summary>Un grupo de un gráfico con series: el valor del grupo (o el índice del periodo), el de la serie (null sin series), el recuento y la suma.</summary>
public sealed record TwoWayResult(object? First, object? Second, int Count, decimal Sum);

/// <summary>La clave de un grupo por dos valores (EF Core agrupa por un objeto con propiedades, como un tipo anónimo).</summary>
public sealed class GroupKey<TFirst, TSecond>
{
    public TFirst First { get; set; } = default!;
    public TSecond Second { get; set; } = default!;
}

/// <summary>
/// Agregados genéricos sobre una tabla conocida por sus metadatos, para los widgets de inicio: sumar un campo y agrupar
/// por otro contando o sumando. Como <see cref="TableQuery"/>, construye las expresiones en tiempo de ejecución para que
/// EF Core las traduzca a SQL; nada se trae a memoria.
/// </summary>
public static class TableAggregates
{
    /// <summary>Suma de un campo numérico sobre las filas de <paramref name="source"/> (ya filtradas), o 0 si no hay ninguna.</summary>
    public static async Task<decimal> SumAsync(IQueryable source, TableMetadata table, FieldMetadata field, CancellationToken cancellationToken = default)
    {
        var parameter = Expression.Parameter(table.ClrType, "e");
        var selector = Expression.Lambda(AsDecimal(Expression.Property(parameter, field.Property)), parameter);
        var select = typeof(Queryable).GetMethods().Single(m => m.Name == nameof(Queryable.Select) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2)
            .MakeGenericMethod(table.ClrType, typeof(decimal));
        var values = (IQueryable<decimal>)source.Provider.CreateQuery(Expression.Call(select, source.Expression, Expression.Quote(selector)));
        return await values.SumAsync(cancellationToken);
    }

    /// <summary>Las filas de <paramref name="source"/> agrupadas por <paramref name="groupBy"/>, con el recuento y la suma de <paramref name="value"/> (0 si no se suma nada).</summary>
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
    /// El total de un campo numérico sobre las filas de <paramref name="source"/> (ya filtradas), para la barra de totales de
    /// una lista: suma, media, mínimo o máximo. El campo se lee con <see cref="TableQuery.ValueOf"/>, así que vale también un
    /// FlowField o un campo de una extensión de tabla (con <paramref name="sources"/>). Sin filas, la suma es 0 y el resto null.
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
            // Una tabla virtual: las filas ya están en memoria.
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

    /// <summary>Las filas cuya fecha <paramref name="date"/> cae en el tramo <c>[Start, End)</c> del periodo.</summary>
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
    /// Las filas agrupadas por el periodo de <paramref name="date"/> en el que caen (<paramref name="periods"/>, consecutivos
    /// y en orden) y, si se pide, por <paramref name="series"/>: recuento y suma de <paramref name="value"/> en cada uno. El
    /// periodo de cada fila es un <c>CASE</c> sobre las fronteras ya calculadas en la zona del usuario, así que el corte es
    /// exacto sin funciones de fecha de PostgreSQL. Solo salen los grupos con filas; <see cref="TwoWayResult.First"/> es el
    /// índice del periodo.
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

    /// <summary>Las filas agrupadas por <paramref name="groupBy"/> y, si se pide, por <paramref name="series"/>, con recuento y suma.</summary>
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
        // EF Core agrupa por un objeto con propiedades (como un tipo anónimo); el segundo valor es 0 si no hay serie.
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

    /// <summary>La frontera del periodo como constante del tipo de la fecha: <c>DateOnly</c>, <c>DateTime</c> UTC o <c>DateTimeOffset</c>.</summary>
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

    /// <summary>El campo como <c>decimal</c>, sea cual sea su tipo numérico; un valor nulo cuenta como 0.</summary>
    private static Expression AsDecimal(Expression property)
    {
        Expression value = property;
        if (Nullable.GetUnderlyingType(property.Type) is { } underlying)
            value = Expression.Coalesce(property, Expression.Default(underlying));
        return value.Type == typeof(decimal) ? value : Expression.Convert(value, typeof(decimal));
    }

    /// <summary>Si el campo se puede sumar.</summary>
    public static bool IsSummable(FieldMetadata field)
    {
        var type = Nullable.GetUnderlyingType(field.ClrType) ?? field.ClrType;
        return type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(decimal) || type == typeof(double) || type == typeof(float);
    }
}
