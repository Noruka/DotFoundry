using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime.Security;
using DotFoundry.Security;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.RoleCenters;

/// <summary>A chart slice: the group value (as returned by the database), its text and the figure.</summary>
public sealed record ChartGroup(object? Key, decimal Value);

/// <summary>An axis category of a chart with series or by period: the group value, or the period when grouped by date.</summary>
public sealed record ChartCategory(object? Key, WidgetPeriod? Period);

/// <summary>A series: the value of the <c>Series</c> field (null without series) and whether it is "Other", the sum of those that do not fit.</summary>
public sealed record ChartSeriesKey(object? Key, bool Other = false);

/// <summary>A chart with series or by period: axis categories, series and each series' figure per category (<c>Values[series][category]</c>).</summary>
public sealed record ChartData(IReadOnlyList<ChartCategory> Categories, IReadOnlyList<ChartSeriesKey> Series, IReadOnlyList<decimal[]> Values);

/// <summary>
/// The figure of a cue or value widget: the current period's value (null when there is no base, such as a rate with no
/// rows), the compared period's value (when comparing) and the current slice, which the cue applies when opening the list.
/// </summary>
public sealed record CueValue(decimal? Value, decimal? Previous, WidgetPeriod? Period)
{
    /// <summary>The relative change against the compared period (0.25 = +25 %), or null when not comparing or the previous value is 0.</summary>
    public decimal? Change => Previous is { } previous && previous != 0 && Value is { } value ? (value - previous) / Math.Abs(previous) : null;
}

/// <summary>
/// Each widget's data, computed in PostgreSQL with the widget's fixed filters: a cue's figure, the rows of a summary list
/// and the groups of a chart. Filters are translated by name into <see cref="ListFilter"/>, the same ones the list is
/// opened with afterwards.
/// </summary>
public sealed class WidgetDataService(IDbContextFactory<PlatformDbContext> factory, TableService tables, TimeProvider time, IPermissions? permissions = null,
    DotFoundry.Extensions.ICurrentUser? user = null, UserTimeZone? zone = null, IServiceProvider? services = null, Environments.EnvironmentAccessor? session = null)
{
    private readonly IPermissions _permissions = permissions ?? AllowAllPermissions.Instance;

    /// <summary>Maximum computation time of a value widget.</summary>
    public static TimeSpan ValueTimeout { get; set; } = TimeSpan.FromSeconds(5);

    private TimeZoneInfo Zone => zone?.Current ?? TimeZoneInfo.Utc;

    /// <summary>
    /// Whether the caller can see the widget. Table widgets require reading the table; value widgets, reading the tables
    /// they declare with <c>Reads</c>; link widgets are always visible (each link is filtered separately).
    /// </summary>
    public bool CanShow(WidgetMetadata widget)
        => (widget.Table is null || _permissions.Can(widget.Table.ClrType, TablePermission.Read))
           && widget.Layout.Reads.All(t => _permissions.Can(t, TablePermission.Read));

    /// <summary>The widget's fixed filters as list filters (the ones the cue opens).</summary>
    public static IReadOnlyList<ListFilter> Filters(WidgetLayout layout)
        => [.. layout.Filters.Select(f => new ListFilter(f.Property.Name, Enum.Parse<ListOperator>(f.Operator.ToString()), f.Value, f.ValueEnd))];

    /// <summary>A cue's figure: count or sum of the rows that match the filters.</summary>
    public async Task<decimal> CueAsync(WidgetMetadata widget, CancellationToken cancellationToken = default)
        => (await CueValueAsync(widget, cancellationToken)).Value ?? 0m;

    /// <summary>
    /// A cue's figure with its period, comparison and rate: the count or sum of the rows that match the filters and fall
    /// in the current period (if declared), the same for the compared period and, for a rate, the ratio with the rows that
    /// also match the numerator filters.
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
    /// The value of a <see cref="ValueWidget{T}"/>: instantiates the widget inside an extension execution and calls its
    /// computation with the current period (and the compared one, when comparing), in a transaction that is never
    /// committed and limited by <see cref="ValueTimeout"/>.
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
            // No CompleteAsync: anything the computation changed is rolled back.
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

    /// <summary>The first rows of a summary list, with its filters and sort order.</summary>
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

    /// <summary>A chart's groups, ordered from highest to lowest figure.</summary>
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
    /// A chart with series or by period. By period, the categories are the last <see cref="WidgetLayout.Periods"/> periods
    /// (in order, with 0 for those without rows); otherwise, the groups from highest to lowest. With series, each value of
    /// <c>Series</c> is a series, ordered by weight; from <see cref="WidgetDefaults.MaxSeries"/> on, the rest are summed into one.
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

    /// <summary>A group value as a dictionary key (null included).</summary>
    private readonly record struct Boxed(object? Value);
}
