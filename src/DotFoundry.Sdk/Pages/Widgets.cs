using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>Role Center widget kinds. Each one is rendered by a UI engine component.</summary>
public enum WidgetKind
{
    /// <summary>Cue: a count or a sum that opens the filtered list when clicked.</summary>
    Cue,
    /// <summary>Summary list: the first rows of a table with some columns, opening the card when a row is clicked.</summary>
    List,
    /// <summary>Chart: rows grouped by a field, counted or summed.</summary>
    Chart,
    /// <summary>Quick links to pages or addresses.</summary>
    Links,
    /// <summary>A value computed by the extension in C# (<see cref="ValueWidget{T}"/>), with or without comparison to another period.</summary>
    Value,
}

/// <summary>What is computed over the rows of a cue or of each chart group.</summary>
public enum WidgetAggregate
{
    Count,
    Sum,
}

/// <summary>How a chart is drawn.</summary>
public enum ChartKind
{
    Bar,
    HorizontalBar,
    Pie,
    Donut,
    /// <summary>One line per series; meant for trends over periods.</summary>
    Line,
    /// <summary>Like the line, with the area filled (stacked if there are series).</summary>
    Area,
    /// <summary>Bars with stacked series.</summary>
    StackedBar,
}

/// <summary>Time span to group or bound by a date. Weeks start on Monday; boundaries are in the user's time zone.</summary>
public enum DatePeriod
{
    Day,
    Week,
    Month,
    Quarter,
    Year,
}

/// <summary>Which period a cue is compared with.</summary>
public enum Comparison
{
    /// <summary>The immediately preceding period (last month versus this one).</summary>
    PreviousPeriod,
    /// <summary>The same period of the previous year (last year's November versus this November).</summary>
    SamePeriodLastYear,
}

/// <summary>Which direction of change is good: the variation shows green if it goes that way and red otherwise.</summary>
public enum Better
{
    Higher,
    Lower,
}

/// <summary>
/// Operators of a widget's fixed filters. They have the same names as list filters, so the runtime maps them by name
/// and the cue opens the list with the same filter applied.
/// </summary>
public enum FilterOperator
{
    Equals,
    NotEquals,
    IsEmpty,
    IsNotEmpty,
    Contains,
    StartsWith,
    GreaterThan,
    LessThan,
    GreaterOrEqual,
    LessOrEqual,
    Between,
    In,
    IsTrue,
    IsFalse,
    /// <summary>A period relative to today: <c>Value</c> is its name (<c>Today</c>, <c>ThisWeek</c>, <c>LastMonth</c>…).</summary>
    DateIs,
    /// <summary>In the last N: <c>Value</c> is the amount and <c>ValueEnd</c> the unit (<c>Days</c>, <c>Weeks</c>, <c>Months</c>…).</summary>
    InLast,
    /// <summary>
    /// A filter in filter syntax in <c>Value</c> (<c>Open|Pending</c>, <c>&lt;t</c>, <c>-CM..CM</c>, <c>&lt;&gt;''</c>);
    /// relative dates are resolved every time the widget is computed.
    /// </summary>
    Matches,
}

/// <summary>
/// Base of every Role Center widget. A widget is a C# class with attributes, like a page: it is identified by its full
/// type name, carries <c>[Caption]</c>, and any extension can declare its own. The tenant's widget catalog is the union
/// of those declared by the installed extensions, and each user chooses which ones to have on their home page.
/// </summary>
public abstract class Widget
{
    public abstract WidgetKind Kind { get; }

    /// <summary>Table the widget works on, or null if it reads no data (links).</summary>
    public virtual Type? EntityType => null;

    /// <summary>Runs <c>Build</c> and returns the declaration; called by the metadata compiler.</summary>
    public abstract WidgetLayout BuildLayout();
}

/// <summary>Cue: a big number (row count or sum of a field, with fixed filters) that opens the filtered list.</summary>
public abstract class CueWidget<TEntity> : Widget where TEntity : TableEntity
{
    public override WidgetKind Kind => WidgetKind.Cue;
    public override Type? EntityType => typeof(TEntity);

    protected abstract void Build(CueBuilder<TEntity> cue);

    public override WidgetLayout BuildLayout()
    {
        var builder = new CueBuilder<TEntity>();
        Build(builder);
        return builder.ToLayout();
    }
}

/// <summary>Summary list: the first rows of a table, opening the card when a row is clicked and the full list with "View all".</summary>
public abstract class ListWidget<TEntity> : Widget where TEntity : TableEntity
{
    public override WidgetKind Kind => WidgetKind.List;
    public override Type? EntityType => typeof(TEntity);

    protected abstract void Build(ListWidgetBuilder<TEntity> list);

    public override WidgetLayout BuildLayout()
    {
        var builder = new ListWidgetBuilder<TEntity>();
        Build(builder);
        return builder.ToLayout();
    }
}

/// <summary>Chart: rows grouped by a field and counted or summed; clicking a segment opens the list filtered by that group.</summary>
public abstract class ChartWidget<TEntity> : Widget where TEntity : TableEntity
{
    public override WidgetKind Kind => WidgetKind.Chart;
    public override Type? EntityType => typeof(TEntity);

    protected abstract void Build(ChartBuilder<TEntity> chart);

    public override WidgetLayout BuildLayout()
    {
        var builder = new ChartBuilder<TEntity>();
        Build(builder);
        return builder.ToLayout();
    }
}

/// <summary>Quick links: platform pages or addresses.</summary>
public abstract class LinksWidget : Widget
{
    public override WidgetKind Kind => WidgetKind.Links;

    protected abstract void Build(LinksBuilder links);

    public override WidgetLayout BuildLayout()
    {
        var builder = new LinksBuilder();
        Build(builder);
        return builder.ToLayout();
    }
}

/// <summary>
/// Value widget: a figure computed by the extension in C#, with a declared type (<c>int</c>, <c>long</c>,
/// <c>decimal</c>, <c>double</c> or <c>TimeSpan</c>; DF0325) checked by the C# compiler. <see cref="ComputeAsync"/>
/// receives the relevant period (<see cref="ValueWidgetBuilder.Period"/>) and runs inside a transaction that is rolled
/// back; with <see cref="ValueWidgetBuilder.Compare"/> it is also called with the previous period.
/// </summary>
public abstract class ValueWidget<T> : Widget where T : struct
{
    public override WidgetKind Kind => WidgetKind.Value;

    /// <summary>The period's value; <paramref name="period"/> covers all time if the widget declares no period.</summary>
    protected abstract Task<T> ComputeAsync(IDataContext data, WidgetPeriod period, CancellationToken cancellationToken);

    protected virtual void Build(ValueWidgetBuilder value) { }

    public override WidgetLayout BuildLayout()
    {
        var builder = new ValueWidgetBuilder();
        Build(builder);
        return builder.ToLayout(typeof(T));
    }

    /// <summary>Called by the runtime; returns the value converted to <c>decimal</c> (a <c>TimeSpan</c>, in seconds).</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public async Task<decimal> ComputeValueAsync(IDataContext data, WidgetPeriod period, CancellationToken cancellationToken)
    {
        object value = await ComputeAsync(data, period, cancellationToken);
        return value switch
        {
            TimeSpan span => (decimal)span.TotalSeconds,
            double d when double.IsNaN(d) || double.IsInfinity(d) => 0m,
            _ => Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture),
        };
    }
}

/// <summary>
/// The time span a <see cref="ValueWidget{T}"/> computes: from <see cref="Start"/> (inclusive) to <see cref="End"/>
/// (exclusive), as UTC instants of the boundaries in the user's time zone. <see cref="StartDate"/> and
/// <see cref="EndDate"/> are the same boundaries as dates, for <c>DateOnly</c> fields. Without a declared period
/// (<see cref="IsAll"/>), it covers all time.
/// </summary>
public sealed record WidgetPeriod(DateTimeOffset Start, DateTimeOffset End, DateOnly StartDate, DateOnly EndDate, DatePeriod? Kind)
{
    public bool IsAll => Kind is null;

    public static WidgetPeriod All { get; } = new(DateTimeOffset.MinValue, DateTimeOffset.MaxValue, DateOnly.MinValue, DateOnly.MaxValue, null);

    /// <summary>Whether an instant falls within the span.</summary>
    public bool Contains(DateTimeOffset instant) => instant >= Start && instant < End;

    /// <summary>Whether a date falls within the span.</summary>
    public bool Contains(DateOnly date) => date >= StartDate && date < EndDate;
}

/// <summary>Common to widgets that read a table: fixed filters and the page they open.</summary>
public abstract class DataWidgetBuilder<TEntity, TBuilder> where TEntity : TableEntity where TBuilder : DataWidgetBuilder<TEntity, TBuilder>
{
    private protected readonly List<WidgetFilter> Filters = [];
    private protected Type? OpensPageType;
    private protected string? OpensHref;
    private protected string? IconName;

    /// <summary>Fixed filter on a field; a cue also applies it to the list it opens.</summary>
    public TBuilder Where<TValue>(Expression<Func<TEntity, TValue>> field, FilterOperator op, object? value = null, object? valueEnd = null)
    {
        Filters.Add(new WidgetFilter(ExpressionHelper.Property(field), op, value, valueEnd));
        return (TBuilder)this;
    }

    /// <summary>
    /// Fixed filter in filter syntax: <c>Where(t =&gt; t.DueDate, "&lt;t")</c> (overdue),
    /// <c>Where(t =&gt; t.State, "Open|Pending")</c>. The compiler validates it against the field's type (DF0082).
    /// </summary>
    public TBuilder Where<TValue>(Expression<Func<TEntity, TValue>> field, string filter)
        => Where(field, FilterOperator.Matches, filter);

    /// <summary>List opened on click; by default, the table's first list.</summary>
    public TBuilder OpensPage<TPage>() where TPage : ListPage<TEntity>
    {
        OpensPageType = typeof(TPage);
        OpensHref = null;
        return (TBuilder)this;
    }

    /// <summary>Address opened on click, for targets that are not declarative pages (the <c>/jobs</c> dashboard, an external site).</summary>
    public TBuilder OpensUrl(string href)
    {
        OpensHref = href;
        OpensPageType = null;
        return (TBuilder)this;
    }

    /// <summary>Icon shown with the widget (<c>Icon.Users</c>, see <see cref="Pages.Icon"/>).</summary>
    public TBuilder Icon([IconName] string name)
    {
        IconName = name;
        return (TBuilder)this;
    }
}

public sealed class CueBuilder<TEntity> : DataWidgetBuilder<TEntity, CueBuilder<TEntity>> where TEntity : TableEntity
{
    private WidgetAggregate _aggregate = WidgetAggregate.Count;
    private PropertyInfo? _value;
    private string? _format;
    private string? _description;

    internal CueBuilder() { }

    /// <summary>Counts the rows that match the filters (the default).</summary>
    public CueBuilder<TEntity> Count() { _aggregate = WidgetAggregate.Count; _value = null; return this; }

    /// <summary>Sums a numeric field of the rows that match the filters.</summary>
    public CueBuilder<TEntity> Sum<TValue>(Expression<Func<TEntity, TValue>> field)
    {
        _aggregate = WidgetAggregate.Sum;
        _value = ExpressionHelper.Property(field);
        return this;
    }

    /// <summary>.NET number format (<c>N0</c>, <c>C2</c>).</summary>
    public CueBuilder<TEntity> Format(string format) { _format = format; return this; }

    /// <summary>Short text under the figure.</summary>
    public CueBuilder<TEntity> Description(string text) { _description = text; return this; }

    /// <summary>
    /// Counts (or sums) only the rows of the current period by a date: <c>Period(d =&gt; d.DecidedAt, DatePeriod.Month)</c>
    /// is "this month". Clicking the cue opens the list with that range applied. The field must be a date (DF0323).
    /// </summary>
    public CueBuilder<TEntity> Period<TValue>(Expression<Func<TEntity, TValue>> date, DatePeriod period)
    {
        _periodField = ExpressionHelper.Property(date);
        _period = period;
        return this;
    }

    /// <summary>Shows the variation against another period, green or red according to <paramref name="better"/>. Requires <see cref="Period"/> (DF0324).</summary>
    public CueBuilder<TEntity> Compare(Comparison comparison = Comparison.PreviousPeriod, Better better = Better.Higher)
    {
        _compare = comparison;
        _better = better;
        return this;
    }

    /// <summary>
    /// Turns the figure into a rate: the rows that also match <paramref name="numerator"/>'s filters divided by the total
    /// (<c>Rate(r =&gt; r.Where(d =&gt; d.Result, "Approved"))</c> is the approval rate). Shown as a percentage.
    /// </summary>
    public CueBuilder<TEntity> Rate(Action<RateBuilder<TEntity>> numerator)
    {
        var rate = new RateBuilder<TEntity>();
        numerator(rate);
        _rate = rate.Filters;
        return this;
    }

    private PropertyInfo? _periodField;
    private DatePeriod? _period;
    private Comparison? _compare;
    private Better _better = Better.Higher;
    private IReadOnlyList<WidgetFilter>? _rate;

    internal WidgetLayout ToLayout() => new(WidgetKind.Cue, Filters, OpensPageType, OpensHref, IconName)
    {
        Aggregate = _aggregate,
        ValueProperty = _value,
        Format = _format ?? (_rate is not null ? "P1" : _aggregate == WidgetAggregate.Count ? "N0" : "N2"),
        Description = _description,
        PeriodProperty = _periodField,
        Period = _period,
        Compare = _compare,
        Better = _better,
        RateFilters = _rate,
        DefaultColumnSpan = 3,
        DefaultRowSpan = 3,
    };
}

public sealed class ListWidgetBuilder<TEntity> : DataWidgetBuilder<TEntity, ListWidgetBuilder<TEntity>> where TEntity : TableEntity
{
    private readonly List<FieldBuilder> _columns = [];
    private PropertyInfo? _orderBy;
    private bool _descending;
    private int _take = WidgetDefaults.ListRows;

    internal ListWidgetBuilder() { }

    public FieldBuilder Column<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var column = new FieldBuilder(ExpressionHelper.Property(selector));
        _columns.Add(column);
        return column;
    }

    public ListWidgetBuilder<TEntity> OrderBy<TValue>(Expression<Func<TEntity, TValue>> selector, bool descending = false)
    {
        _orderBy = ExpressionHelper.Property(selector);
        _descending = descending;
        return this;
    }

    /// <summary>How many rows are shown (1 to 50; 5 by default).</summary>
    public ListWidgetBuilder<TEntity> Take(int rows)
    {
        _take = Math.Clamp(rows, 1, WidgetDefaults.MaxListRows);
        return this;
    }

    internal WidgetLayout ToLayout() => new(WidgetKind.List, Filters, OpensPageType, OpensHref, IconName)
    {
        Columns = _columns.Select(c => c.ToLayout()).ToList(),
        OrderBy = _orderBy,
        OrderDescending = _descending,
        Take = _take,
        DefaultColumnSpan = 6,
        DefaultRowSpan = 7,
    };
}

public sealed class ChartBuilder<TEntity> : DataWidgetBuilder<TEntity, ChartBuilder<TEntity>> where TEntity : TableEntity
{
    private PropertyInfo? _groupBy;
    private WidgetAggregate _aggregate = WidgetAggregate.Count;
    private PropertyInfo? _value;
    private ChartKind _chart = ChartKind.Bar;
    private string? _format;

    internal ChartBuilder() { }

    private DatePeriod? _period;
    private int _periods = WidgetDefaults.Periods;
    private PropertyInfo? _series;

    /// <summary>Field the rows are grouped by (an enum, a text, a yes/no).</summary>
    public ChartBuilder<TEntity> GroupBy<TValue>(Expression<Func<TEntity, TValue>> field)
    {
        _groupBy = ExpressionHelper.Property(field);
        _period = null;
        return this;
    }

    /// <summary>
    /// Groups by periods of a date (day, week, month, quarter or year), the last <see cref="Periods"/> up to the current
    /// one, with 0 for those without rows. The field must be a date (DF0323).
    /// </summary>
    public ChartBuilder<TEntity> GroupBy<TValue>(Expression<Func<TEntity, TValue>> date, DatePeriod period)
    {
        _groupBy = ExpressionHelper.Property(date);
        _period = period;
        return this;
    }

    /// <summary>How many periods are drawn, ending with the current one (12 by default, 1 to 60).</summary>
    public ChartBuilder<TEntity> Periods(int count)
    {
        _periods = Math.Clamp(count, 1, WidgetDefaults.MaxPeriods);
        return this;
    }

    /// <summary>Second grouping: one series per value of the field (stacked bars, one line per value). Not allowed on pie or donut (DF0324).</summary>
    public ChartBuilder<TEntity> Series<TValue>(Expression<Func<TEntity, TValue>> field)
    {
        _series = ExpressionHelper.Property(field);
        return this;
    }

    public ChartBuilder<TEntity> Count() { _aggregate = WidgetAggregate.Count; _value = null; return this; }

    public ChartBuilder<TEntity> Sum<TValue>(Expression<Func<TEntity, TValue>> field)
    {
        _aggregate = WidgetAggregate.Sum;
        _value = ExpressionHelper.Property(field);
        return this;
    }

    public ChartBuilder<TEntity> Kind(ChartKind kind) { _chart = kind; return this; }

    /// <summary>.NET format of the values in the tooltip.</summary>
    public ChartBuilder<TEntity> Format(string format) { _format = format; return this; }

    internal WidgetLayout ToLayout()
    {
        if (_groupBy is null)
            throw new InvalidOperationException("A chart widget needs GroupBy.");
        return new(WidgetKind.Chart, Filters, OpensPageType, OpensHref, IconName)
        {
            GroupBy = _groupBy,
            Aggregate = _aggregate,
            ValueProperty = _value,
            Chart = _chart,
            GroupPeriod = _period,
            Periods = _periods,
            SeriesBy = _series,
            Format = _format ?? (_aggregate == WidgetAggregate.Count ? "N0" : "N2"),
            DefaultColumnSpan = 6,
            DefaultRowSpan = 7,
        };
    }
}

public sealed class LinksBuilder
{
    private readonly List<WidgetLink> _links = [];
    private string? _icon;

    internal LinksBuilder() { }

    /// <summary>Link to a declarative page (a list, or a card that opens a new record), with an optional icon (<see cref="Pages.Icon"/>).</summary>
    public LinksBuilder Page<TPage>(string? caption = null, [IconName] string? icon = null, string? description = null) where TPage : PageDefinition
    {
        _links.Add(new WidgetLink(typeof(TPage), null, caption, icon, description));
        return this;
    }

    /// <summary>Link to a platform address (the <c>/jobs</c> dashboard) or an external one.</summary>
    public LinksBuilder Url(string href, string caption, [IconName] string? icon = null, string? description = null)
    {
        _links.Add(new WidgetLink(null, href, caption, icon, description));
        return this;
    }

    /// <summary>Icon shown with the widget (<see cref="Pages.Icon"/>).</summary>
    public LinksBuilder Icon([IconName] string name) { _icon = name; return this; }

    internal WidgetLayout ToLayout() => new(WidgetKind.Links, [], null, null, _icon)
    {
        Links = _links,
        DefaultColumnSpan = 3,
        DefaultRowSpan = 7,
    };
}

/// <summary>The filters added to a rate's numerator (<see cref="CueBuilder{TEntity}.Rate"/>).</summary>
public sealed class RateBuilder<TEntity> where TEntity : TableEntity
{
    internal List<WidgetFilter> Filters { get; } = [];

    internal RateBuilder() { }

    public RateBuilder<TEntity> Where<TValue>(Expression<Func<TEntity, TValue>> field, FilterOperator op, object? value = null, object? valueEnd = null)
    {
        Filters.Add(new WidgetFilter(ExpressionHelper.Property(field), op, value, valueEnd));
        return this;
    }

    /// <summary>Filter in filter syntax (<c>"Approved"</c>, <c>"Open|Pending"</c>).</summary>
    public RateBuilder<TEntity> Where<TValue>(Expression<Func<TEntity, TValue>> field, string filter)
        => Where(field, FilterOperator.Matches, filter);
}

/// <summary>How a <see cref="ValueWidget{T}"/> is presented: period, comparison, format and where it leads.</summary>
public sealed class ValueWidgetBuilder
{
    private DatePeriod? _period;
    private Comparison? _compare;
    private Better _better = Better.Higher;
    private string? _format;
    private string? _description;
    private string? _icon;
    private Type? _opens;
    private string? _href;
    private readonly List<Type> _reads = [];

    internal ValueWidgetBuilder() { }

    /// <summary>Computes the current period (this month, this week…) instead of all time.</summary>
    public ValueWidgetBuilder Period(DatePeriod period) { _period = period; return this; }

    /// <summary>Shows the variation against another period. Requires <see cref="Period"/> (DF0324).</summary>
    public ValueWidgetBuilder Compare(Comparison comparison = Comparison.PreviousPeriod, Better better = Better.Higher)
    {
        _compare = comparison;
        _better = better;
        return this;
    }

    /// <summary>.NET number format (<c>N0</c>, <c>P1</c>); a <c>TimeSpan</c> without a format is written as a duration.</summary>
    public ValueWidgetBuilder Format(string format) { _format = format; return this; }

    public ValueWidgetBuilder Description(string text) { _description = text; return this; }

    /// <summary>Icon shown with the widget (<see cref="Pages.Icon"/>).</summary>
    public ValueWidgetBuilder Icon([IconName] string name) { _icon = name; return this; }

    /// <summary>
    /// Table the computation reads: the widget is only offered and rendered to users who can read it (extension code does
    /// not go through permissions, so this is what prevents showing a figure from data the user cannot see).
    /// </summary>
    public ValueWidgetBuilder Reads<TEntity>() where TEntity : TableEntity { _reads.Add(typeof(TEntity)); return this; }

    /// <summary>Page opened when clicking the figure.</summary>
    public ValueWidgetBuilder OpensPage<TPage>() where TPage : PageDefinition { _opens = typeof(TPage); _href = null; return this; }

    public ValueWidgetBuilder OpensUrl(string href) { _href = href; _opens = null; return this; }

    internal WidgetLayout ToLayout(Type valueType) => new(WidgetKind.Value, [], _opens, _href, _icon)
    {
        ValueType = valueType,
        Period = _period,
        Compare = _compare,
        Better = _better,
        Format = _format,
        Description = _description,
        Reads = _reads,
        DefaultColumnSpan = 3,
        DefaultRowSpan = 3,
    };
}

public static class WidgetDefaults
{
    public const int ListRows = 5;
    public const int MaxListRows = 50;
    /// <summary>Default number of periods of a date chart.</summary>
    public const int Periods = 12;
    public const int MaxPeriods = 60;
    /// <summary>Series of a chart: the largest ones; the rest are added up under "Other".</summary>
    public const int MaxSeries = 8;
}

/// <summary>Fixed filter of a widget: property, operator and value (of the field's type or its text).</summary>
public sealed record WidgetFilter(PropertyInfo Property, FilterOperator Operator, object? Value = null, object? ValueEnd = null);

/// <summary>A quick link: to a page by its type or to an address.</summary>
public sealed record WidgetLink(Type? PageType, string? Href, string? Caption, string? Icon, string? Description);

/// <summary>Immutable result of a widget's <c>Build</c>: what the runtime queries and the UI engine renders.</summary>
public sealed record WidgetLayout(WidgetKind Kind, IReadOnlyList<WidgetFilter> Filters, Type? OpensPageType, string? OpensHref, string? Icon)
{
    public WidgetAggregate Aggregate { get; init; } = WidgetAggregate.Count;
    /// <summary>Field summed when <see cref="Aggregate"/> is <see cref="WidgetAggregate.Sum"/>.</summary>
    public PropertyInfo? ValueProperty { get; init; }
    public PropertyInfo? GroupBy { get; init; }
    /// <summary>If the chart groups <see cref="GroupBy"/> by date periods, which ones.</summary>
    public DatePeriod? GroupPeriod { get; init; }
    /// <summary>How many periods a date chart draws, ending with the current one.</summary>
    public int Periods { get; init; } = WidgetDefaults.Periods;
    /// <summary>Second grouping of the chart: one series per value.</summary>
    public PropertyInfo? SeriesBy { get; init; }
    /// <summary>The date that bounds a cue to the current period (<see cref="Period"/>).</summary>
    public PropertyInfo? PeriodProperty { get; init; }
    /// <summary>The current period of a cue or a value widget.</summary>
    public DatePeriod? Period { get; init; }
    public Comparison? Compare { get; init; }
    public Better Better { get; init; } = Better.Higher;
    /// <summary>Numerator filters if the cue is a rate.</summary>
    public IReadOnlyList<WidgetFilter>? RateFilters { get; init; }
    /// <summary>The type returned by a <see cref="ValueWidget{T}"/>.</summary>
    public Type? ValueType { get; init; }
    /// <summary>Tables a viewer of a value widget must be able to read.</summary>
    public IReadOnlyList<Type> Reads { get; init; } = [];
    public ChartKind Chart { get; init; } = ChartKind.Bar;
    public string? Format { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<PageFieldLayout> Columns { get; init; } = [];
    public PropertyInfo? OrderBy { get; init; }
    public bool OrderDescending { get; init; }
    public int Take { get; init; } = WidgetDefaults.ListRows;
    public IReadOnlyList<WidgetLink> Links { get; init; } = [];
    /// <summary>Size the widget takes in a Role Center unless told otherwise (columns out of 12, grid rows).</summary>
    public int DefaultColumnSpan { get; init; } = 3;
    public int DefaultRowSpan { get; init; } = 3;
}
