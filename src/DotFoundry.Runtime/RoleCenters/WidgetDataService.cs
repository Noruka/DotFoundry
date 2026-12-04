using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime.Security;
using DotFoundry.Security;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.RoleCenters;

/// <summary>Un tramo de un gráfico: el valor del grupo (tal cual sale de la base), su texto y la cifra.</summary>
public sealed record ChartGroup(object? Key, decimal Value);

/// <summary>Una categoría del eje de un gráfico con series o por periodo: el valor del grupo, o el periodo si se agrupa por fecha.</summary>
public sealed record ChartCategory(object? Key, WidgetPeriod? Period);

/// <summary>Una serie: el valor del campo de <c>Series</c> (null sin series) y si es «Other», la suma de las que no caben.</summary>
public sealed record ChartSeriesKey(object? Key, bool Other = false);

/// <summary>Un gráfico con series o por periodo: categorías del eje, series y la cifra de cada serie en cada categoría (<c>Values[serie][categoría]</c>).</summary>
public sealed record ChartData(IReadOnlyList<ChartCategory> Categories, IReadOnlyList<ChartSeriesKey> Series, IReadOnlyList<decimal[]> Values);

/// <summary>
/// La cifra de un indicador o de un widget de valor: el valor del periodo actual (null si no hay base, como una tasa sin filas),
/// el del periodo con el que se compara (si se compara) y el tramo actual, que el indicador pone al abrir la lista.
/// </summary>
public sealed record CueValue(decimal? Value, decimal? Previous, WidgetPeriod? Period)
{
    /// <summary>La variación relativa frente al periodo comparado (0,25 = +25 %), o null si no se compara o el anterior es 0.</summary>
    public decimal? Change => Previous is { } previous && previous != 0 && Value is { } value ? (value - previous) / Math.Abs(previous) : null;
}

/// <summary>
/// Los datos de cada widget, calculados en PostgreSQL con los filtros fijos del widget: la cifra de un indicador, las
/// filas de una lista resumida y los grupos de un gráfico. Los filtros se traducen por nombre a <see cref="ListFilter"/>,
/// los mismos con los que después se abre la lista.
/// </summary>
public sealed class WidgetDataService(IDbContextFactory<PlatformDbContext> factory, TableService tables, TimeProvider time, IPermissions? permissions = null,
    DotFoundry.Extensions.ICurrentUser? user = null, UserTimeZone? zone = null, IServiceProvider? services = null, Environments.EnvironmentAccessor? session = null)
{
    private readonly IPermissions _permissions = permissions ?? AllowAllPermissions.Instance;

    /// <summary>Tiempo máximo de cálculo de un widget de valor.</summary>
    public static TimeSpan ValueTimeout { get; set; } = TimeSpan.FromSeconds(5);

    private TimeZoneInfo Zone => zone?.Current ?? TimeZoneInfo.Utc;

    /// <summary>
    /// ¿Puede quien actúa ver el widget? Los de tabla exigen leerla; los de valor, leer las tablas que declaran con
    /// <c>Reads</c>; los de enlaces se ven siempre (cada enlace se filtra aparte).
    /// </summary>
    public bool CanShow(WidgetMetadata widget)
        => (widget.Table is null || _permissions.Can(widget.Table.ClrType, TablePermission.Read))
           && widget.Layout.Reads.All(t => _permissions.Can(t, TablePermission.Read));

    /// <summary>Los filtros fijos del widget como filtros de lista (los que abre el indicador).</summary>
    public static IReadOnlyList<ListFilter> Filters(WidgetLayout layout)
        => [.. layout.Filters.Select(f => new ListFilter(f.Property.Name, Enum.Parse<ListOperator>(f.Operator.ToString()), f.Value, f.ValueEnd))];

    /// <summary>La cifra de un indicador: recuento o suma de las filas que cumplen los filtros.</summary>
    public async Task<decimal> CueAsync(WidgetMetadata widget, CancellationToken cancellationToken = default)
        => (await CueValueAsync(widget, cancellationToken)).Value ?? 0m;

    /// <summary>
    /// La cifra de un indicador con su periodo, su comparación y su tasa: el recuento o la suma de las filas que cumplen los
    /// filtros y caen en el periodo actual (si lo declara), la del periodo comparado y, si es una tasa, el cociente con las
    /// que además cumplen los filtros del numerador.
    /// </summary>
    public async Task<CueValue> CueValueAsync(WidgetMetadata widget, CancellationToken cancellationToken = default)
    {
        var table = widget.Table ?? throw new InvalidOperationException($"Widget {widget.Name} has no table.");
        _permissions.Require(table.ClrType, TablePermission.Read);
        var layout = widget.Layout;
        var current = layout.Period is { } kind && layout.PeriodProperty is not null ? DatePeriods.Current(time.GetUtcNow(), Zone, kind) : null;
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        using var me = FilterExpression.ForUser(user?.UserCode);
        var value = await CueFigureAsync(context, table, layout, current, cancellationToken);
        decimal? previous = null;
        if (current is not null && layout.Compare is { } comparison)
            previous = await CueFigureAsync(context, table, layout, DatePeriods.Compared(current, comparison, Zone), cancellationToken);
        return new CueValue(value, previous, current);
    }

    private async Task<decimal?> CueFigureAsync(PlatformDbContext context, TableMetadata table, WidgetLayout layout, WidgetPeriod? period, CancellationToken cancellationToken)
    {
        var source = TableQuery.Where(context.Query(table), table, Filters(layout), time.GetUtcNow(), context.Query);
        if (period is not null && layout.PeriodProperty is { } date)
            source = TableAggregates.Within(source, table, FieldOf(table, date), period, context.Query);
        var total = await FigureAsync(source, table, layout, cancellationToken);
        if (layout.RateFilters is not { } rate)
            return total;
        if (total == 0)
            return null;
        var part = TableQuery.Where(source, table, ToListFilters(rate), time.GetUtcNow(), context.Query);
        return await FigureAsync(part, table, layout, cancellationToken) / total;
    }

    private static async Task<decimal> FigureAsync(IQueryable source, TableMetadata table, WidgetLayout layout, CancellationToken cancellationToken)
    {
        if (layout.Aggregate == WidgetAggregate.Sum && layout.ValueProperty is { } value)
            return await TableAggregates.SumAsync(source, table, table.Field(value.Name), cancellationToken);
        return await TableQuery.CountAsync(source, cancellationToken);
    }

    private static IReadOnlyList<ListFilter> ToListFilters(IEnumerable<WidgetFilter> filters)
        => [.. filters.Select(f => new ListFilter(f.Property.Name, Enum.Parse<ListOperator>(f.Operator.ToString()), f.Value, f.ValueEnd))];

    /// <summary>
    /// El valor de un <see cref="ValueWidget{T}"/>: instancia el widget dentro de una ejecución de extensión y llama a su
    /// cálculo con el periodo actual (y el comparado, si se compara), en una transacción que nunca se confirma y con
    /// <see cref="ValueTimeout"/> de límite.
    /// </summary>
    public async Task<CueValue> ValueAsync(WidgetMetadata widget, CancellationToken cancellationToken = default)
    {
        if (widget.Layout.Reads.FirstOrDefault(t => !_permissions.Can(t, TablePermission.Read)) is { } denied)
            _permissions.Require(denied, TablePermission.Read);
        var layout = widget.Layout;
        var current = layout.Period is { } kind ? DatePeriods.Current(time.GetUtcNow(), Zone, kind) : WidgetPeriod.All;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ValueTimeout);
        try
        {
            await using var scope = await UnitOfWorkScope.BeginAsync(factory, timeout.Token);
            await using var execution = Extensibility.ExtensionExecution.Begin(scope.Context, services ?? Extensibility.ExtensionExecution.EmptyHost, session?.Current.Services);
            var instance = execution.CreateInstance(widget.ClrType)
                ?? throw new InvalidOperationException($"'{widget.ClrType.FullName}' could not be instantiated.");
            var compute = widget.ClrType.GetMethod("ComputeValueAsync")
                ?? throw new InvalidOperationException($"'{widget.ClrType.FullName}' is not a value widget.");
            async Task<decimal> Run(WidgetPeriod period) => await (Task<decimal>)compute.Invoke(instance, [execution.Data, period, timeout.Token])!;
            var value = await Run(current);
            decimal? previous = layout.Compare is { } comparison && !current.IsAll ? await Run(DatePeriods.Compared(current, comparison, Zone)) : null;
            // Sin CompleteAsync: lo que el cálculo haya cambiado se revierte.
            return new CueValue(value, previous, current.IsAll ? null : current);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The widget took more than {ValueTimeout.TotalSeconds:0} seconds to calculate.");
        }
        catch (System.Reflection.TargetInvocationException e) when (e.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e.InnerException);
            throw;
        }
    }

    /// <summary>Las primeras filas de una lista resumida, con sus filtros y su orden.</summary>
    public async Task<IReadOnlyList<TableEntity>> ListAsync(WidgetMetadata widget, CancellationToken cancellationToken = default)
    {
        var table = widget.Table ?? throw new InvalidOperationException($"Widget {widget.Name} has no table.");
        var query = new ListQuery
        {
            Filters = Filters(widget.Layout),
            Sort = widget.Layout.OrderBy is { } orderBy ? [new ListSort(orderBy.Name, widget.Layout.OrderDescending)] : [],
            Take = widget.Layout.Take,
        };
        var page = await tables.ListAsync(table, query, count: false, cancellationToken);
        return page.Items;
    }

    /// <summary>Los grupos de un gráfico, ordenados de mayor a menor cifra.</summary>
    public async Task<IReadOnlyList<ChartGroup>> ChartAsync(WidgetMetadata widget, CancellationToken cancellationToken = default)
    {
        var table = widget.Table ?? throw new InvalidOperationException($"Widget {widget.Name} has no table.");
        var groupBy = widget.Layout.GroupBy ?? throw new InvalidOperationException($"Widget {widget.Name} has no GroupBy.");
        _permissions.Require(table.ClrType, TablePermission.Read);
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        using var me = FilterExpression.ForUser(user?.UserCode);
        var source = TableQuery.Where(context.Query(table), table, Filters(widget.Layout), time.GetUtcNow(), context.Query);
        var value = widget.Layout.Aggregate == WidgetAggregate.Sum && widget.Layout.ValueProperty is { } property ? table.Field(property.Name) : null;
        var groups = await TableAggregates.GroupAsync(source, table, table.Field(groupBy.Name), value, cancellationToken);
        return [.. groups.Select(g => new ChartGroup(g.Key, value is null ? g.Count : g.Sum)).OrderByDescending(g => g.Value)];
    }

    /// <summary>
    /// Un gráfico con series o por periodo. Por periodo, las categorías son los últimos <see cref="WidgetLayout.Periods"/>
    /// periodos (en orden y con 0 en los que no tienen filas); si no, los grupos de mayor a menor. Con series, cada valor de
    /// <c>Series</c> es una serie, ordenadas por su peso; a partir de <see cref="WidgetDefaults.MaxSeries"/> el resto se suma en una.
    /// </summary>
    public async Task<ChartData> ChartDataAsync(WidgetMetadata widget, CancellationToken cancellationToken = default)
    {
        var table = widget.Table ?? throw new InvalidOperationException($"Widget {widget.Name} has no table.");
        var layout = widget.Layout;
        var groupBy = layout.GroupBy ?? throw new InvalidOperationException($"Widget {widget.Name} has no GroupBy.");
        _permissions.Require(table.ClrType, TablePermission.Read);
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        using var me = FilterExpression.ForUser(user?.UserCode);
        var source = TableQuery.Where(context.Query(table), table, Filters(layout), time.GetUtcNow(), context.Query);
        var value = layout.Aggregate == WidgetAggregate.Sum && layout.ValueProperty is { } property ? table.Field(property.Name) : null;
        var series = layout.SeriesBy is { } s ? FieldOf(table, s) : null;

        List<ChartCategory> categories;
        IReadOnlyList<TwoWayResult> rows;
        Func<TwoWayResult, int> categoryOf;
        if (layout.GroupPeriod is { } kind)
        {
            var periods = DatePeriods.Last(time.GetUtcNow(), Zone, kind, layout.Periods);
            rows = await TableAggregates.PeriodsAsync(source, table, FieldOf(table, groupBy), periods, series, value, context.Query, cancellationToken);
            categories = [.. periods.Select(p => new ChartCategory(null, p))];
            categoryOf = r => (int)r.First!;
        }
        else
        {
            rows = await TableAggregates.GroupAsync(source, table, FieldOf(table, groupBy), series, value, context.Query, cancellationToken);
            var keys = rows.GroupBy(r => new Boxed(r.First)).OrderByDescending(g => g.Sum(r => Figure(r, value))).Select(g => g.Key).ToList();
            categories = [.. keys.Select(k => new ChartCategory(k.Value, null))];
            var index = keys.Select((k, i) => (k, i)).ToDictionary(x => x.k, x => x.i);
            categoryOf = r => index[new Boxed(r.First)];
        }

        var bySeries = rows.GroupBy(r => new Boxed(r.Second)).OrderByDescending(g => g.Sum(r => Figure(r, value))).ToList();
        var kept = bySeries.Count > WidgetDefaults.MaxSeries ? bySeries.Take(WidgetDefaults.MaxSeries - 1).ToList() : bySeries;
        var keys2 = kept.Select(g => new ChartSeriesKey(g.Key.Value)).ToList();
        var other = bySeries.Count > kept.Count;
        if (other) keys2.Add(new ChartSeriesKey(null, Other: true));
        if (keys2.Count == 0) keys2.Add(new ChartSeriesKey(null));
        var values = keys2.Select(_ => new decimal[categories.Count]).ToList();
        var seriesIndex = kept.Select((g, i) => (g.Key, i)).ToDictionary(x => x.Key, x => x.i);
        foreach (var row in rows)
        {
            var at = seriesIndex.TryGetValue(new Boxed(row.Second), out var i) ? i : keys2.Count - 1;
            values[at][categoryOf(row)] += Figure(row, value);
        }
        return new ChartData(categories, keys2, values);
    }

    private static FieldMetadata FieldOf(TableMetadata table, System.Reflection.PropertyInfo property) => table.FindField(property) ?? table.Field(property.Name);

    private static decimal Figure(TwoWayResult row, FieldMetadata? value) => value is null ? row.Count : row.Sum;

    /// <summary>Un valor de grupo como clave de diccionario (null incluido).</summary>
    private readonly record struct Boxed(object? Value);
}
