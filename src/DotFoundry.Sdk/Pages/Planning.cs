using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

// Calendar, kanban and Gantt are page kinds declared with the SDK, like DiagramPage<T>. They are rendered with Blazor
// Blueprint components (BbScheduler, BbSortable, BbGantt); every change the user makes (moving an appointment, dragging
// a card to another column, stretching a bar) validates the field as the card does and saves the row.

/// <summary>View a calendar opens with.</summary>
public enum CalendarView
{
    Day,
    Week,
    /// <summary>Monday to Friday.</summary>
    WorkWeek,
    Month,
}

/// <summary>How much time each Gantt column covers when it opens.</summary>
public enum GanttScale
{
    Day,
    Week,
    Month,
    Quarter,
}

/// <summary>
/// Calendar page: each row is an appointment with a start and an end (or duration), in day, week and month views and,
/// if <see cref="CalendarBuilder{TEntity}.Resource{TValue}"/> is declared, with one lane per resource. Dragging an
/// appointment changes its date (and resource) and stretching it changes its end, validating the fields as the card
/// does; double-click opens the card and clicking an empty slot creates a new row with that date.
/// </summary>
public abstract class CalendarPage<TEntity> : PageDefinition where TEntity : TableEntity
{
    public override PageKind Kind => PageKind.Calendar;
    public override Type EntityType => typeof(TEntity);

    protected abstract void Build(CalendarBuilder<TEntity> calendar);

    public override PageLayout BuildLayout()
    {
        var builder = new CalendarBuilder<TEntity>();
        Build(builder);
        return builder.ToLayout();
    }
}

/// <summary>
/// Kanban page: one column per value of a field (an enum or a relation) and one card per row. Moving a card to another
/// column validates and saves that field, as if it were changed on the card; with
/// <see cref="KanbanBuilder{TEntity}.Order{TValue}"/> its position within the column is saved too.
/// </summary>
public abstract class KanbanPage<TEntity> : PageDefinition where TEntity : TableEntity
{
    public override PageKind Kind => PageKind.Kanban;
    public override Type EntityType => typeof(TEntity);

    protected abstract void Build(KanbanBuilder<TEntity> kanban);

    public override PageLayout BuildLayout()
    {
        var builder = new KanbanBuilder<TEntity>();
        Build(builder);
        return builder.ToLayout();
    }
}

/// <summary>
/// Gantt page: one bar per row between its start and end, with its progress, a hierarchy through a parent field and
/// dependencies read from a link table. Dragging or stretching a bar changes the dates (and the progress, if declared);
/// with <see cref="GanttBuilder{TEntity}.Editable(bool, bool)"/> dependencies are created by dragging from one bar to
/// another.
/// </summary>
public abstract class GanttPage<TEntity> : PageDefinition where TEntity : TableEntity
{
    public override PageKind Kind => PageKind.Gantt;
    public override Type EntityType => typeof(TEntity);

    protected abstract void Build(GanttBuilder<TEntity> gantt);

    public override PageLayout BuildLayout()
    {
        var builder = new GanttBuilder<TEntity>();
        Build(builder);
        return builder.ToLayout();
    }
}

public static class PlanningDefaults
{
    /// <summary>Maximum rows read by a calendar per visible period, by a Gantt, or by each kanban column.</summary>
    public const int MaxRows = 200;

    /// <summary>Absolute row limit for these pages (they are not paged).</summary>
    public const int MaxRowsLimit = 1000;
}

/// <summary>Common to calendar, kanban and Gantt: title, fields, color, fixed filters, card and FactBoxes.</summary>
public abstract class PlanningBuilder<TEntity, TSelf> where TEntity : TableEntity where TSelf : PlanningBuilder<TEntity, TSelf>
{
    private protected readonly List<FieldBuilder> FieldList = [];
    private protected readonly List<WidgetFilter> FilterList = [];
    private protected readonly List<PartBuilder<TEntity>> PartList = [];
    private protected PropertyInfo? TitleProperty;
    private protected PropertyInfo? ColorProperty;
    private protected Type? CardPageType;
    private protected PropertyInfo? OrderProperty;
    private protected bool OrderDescendingValue;
    private protected int MaxRowsValue = PlanningDefaults.MaxRows;
    private protected bool EditableValue = true;

    private protected PlanningBuilder() { }

    private TSelf Self => (TSelf)this;

    /// <summary>Field that gives each appointment, card or task its title. Required.</summary>
    public TSelf Title<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        TitleProperty = ExpressionHelper.Property(selector);
        return Self;
    }

    /// <summary>One more field shown with the title, with the appropriate control (<c>Control(FieldControl.Badge)</c>…).</summary>
    public FieldBuilder Field<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        FieldList.Add(field);
        return field;
    }

    /// <summary>
    /// Field that colors each element: the <see cref="FieldStyle"/> of its value, from the enum member's
    /// <see cref="StyleAttribute"/> or, for a boolean, favorable when true. The colors come from the theme.
    /// </summary>
    public TSelf Color<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        ColorProperty = ExpressionHelper.Property(selector);
        return Self;
    }

    /// <summary>Fixed filter on the rows, with the same operators as widgets.</summary>
    public TSelf Where<TValue>(Expression<Func<TEntity, TValue>> field, FilterOperator op, object? value = null, object? valueEnd = null)
    {
        FilterList.Add(new WidgetFilter(ExpressionHelper.Property(field), op, value, valueEnd));
        return Self;
    }

    /// <summary>Fixed filter in filter syntax (<c>"&lt;&gt;Closed"</c>, <c>"t..+1M"</c>).</summary>
    public TSelf Where<TValue>(Expression<Func<TEntity, TValue>> field, string filter) => Where(field, FilterOperator.Matches, filter);

    /// <summary>Order in which rows are read; by default, the primary key's.</summary>
    public TSelf OrderBy<TValue>(Expression<Func<TEntity, TValue>> selector, bool descending = false)
    {
        OrderProperty = ExpressionHelper.Property(selector);
        OrderDescendingValue = descending;
        return Self;
    }

    /// <summary>Maximum number of rows read (1 to 1000; 200 by default). These pages are not paged.</summary>
    public TSelf MaxRows(int count)
    {
        MaxRowsValue = Math.Clamp(count, 1, PlanningDefaults.MaxRowsLimit);
        return Self;
    }

    /// <summary>With <c>false</c>, read-only: nothing can be dragged (the card still opens).</summary>
    public TSelf Editable(bool editable = true)
    {
        EditableValue = editable;
        return Self;
    }

    /// <summary>Card opened on double-click; by default, the table's first card.</summary>
    public TSelf CardPage<TPage>() where TPage : CardPage<TEntity>
    {
        CardPageType = typeof(TPage);
        return Self;
    }

    /// <summary>FactBox in the right side pane, which follows the selected element.</summary>
    public PartBuilder<TEntity> FactBox<TPart>() where TPart : PageDefinition
    {
        var part = new PartBuilder<TEntity>(typeof(TPart), PartArea.FactBox);
        PartList.Add(part);
        return part;
    }

    private protected PropertyInfo RequireTitle(string page)
        => TitleProperty ?? throw new InvalidOperationException($"A {page} page needs Title(...): the field that names each element.");

    private protected PlanningCommon Common(string page)
        => new(RequireTitle(page), [.. FieldList.Select(f => f.ToLayout().ToReadOnly())], ColorProperty, FilterList, MaxRowsValue, EditableValue);

    private protected PageLayout Layout(CalendarLayout? calendar = null, KanbanLayout? kanban = null, GanttLayout? gantt = null)
        => new([], [], CardPageType, OrderProperty, OrderDescendingValue, Parts: PartList.Select(p => p.ToLayout()).ToList())
        {
            Calendar = calendar,
            Kanban = kanban,
            Gantt = gantt,
        };
}

/// <summary>Declares a calendar: where each appointment's start and end come from, its title, color and resource, and how it opens.</summary>
public sealed class CalendarBuilder<TEntity> : PlanningBuilder<TEntity, CalendarBuilder<TEntity>> where TEntity : TableEntity
{
    private PropertyInfo? _start;
    private PropertyInfo? _startTime;
    private PropertyInfo? _end;
    private PropertyInfo? _duration;
    private PropertyInfo? _resource;
    private CalendarView _view = CalendarView.Week;
    private int _startHour = 8;
    private int _endHour = 18;
    private int _slotMinutes = 30;

    internal CalendarBuilder() { }

    /// <summary>
    /// Start of the appointment: a <see cref="DateTime"/> or <see cref="DateTimeOffset"/> (in UTC) or a
    /// <see cref="DateOnly"/> (the appointment takes the whole day). Required.
    /// </summary>
    public CalendarBuilder<TEntity> Start<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _start = ExpressionHelper.Property(selector);
        _startTime = null;
        return this;
    }

    /// <summary>Start split in two fields: the day (<see cref="DateOnly"/>) and the time (<see cref="TimeOnly"/>), in company time (UTC).</summary>
    public CalendarBuilder<TEntity> Start<TDate, TTime>(Expression<Func<TEntity, TDate>> date, Expression<Func<TEntity, TTime>> time)
    {
        _start = ExpressionHelper.Property(date);
        _startTime = ExpressionHelper.Property(time);
        return this;
    }

    /// <summary>
    /// End of the appointment: the same type as the start or, with a start split in day and time, a <see cref="TimeOnly"/>
    /// on the same day. Without an end or a duration, the appointment lasts one slot (<see cref="Slots"/>) or, if it is
    /// all-day, the day.
    /// </summary>
    public CalendarBuilder<TEntity> End<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _end = ExpressionHelper.Property(selector);
        _duration = null;
        return this;
    }

    /// <summary>Duration in minutes (an integer), instead of an end field.</summary>
    public CalendarBuilder<TEntity> Duration(Expression<Func<TEntity, int>> minutes)
    {
        _duration = ExpressionHelper.Property(minutes);
        _end = null;
        return this;
    }

    /// <summary>
    /// Resource field (a room, a person): one lane per resource in the day and week views, and a resource filter in the
    /// toolbar. If the field has <c>[TableRelation]</c>, the resources are the rows of that table; if it is an enum, its
    /// values. Dragging an appointment to another lane changes this field.
    /// </summary>
    public CalendarBuilder<TEntity> Resource<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _resource = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>View it opens with (week by default); the user changes it in the toolbar.</summary>
    public CalendarBuilder<TEntity> View(CalendarView view) { _view = view; return this; }

    /// <summary>Hours shown by the day and week views (8 to 18 by default).</summary>
    public CalendarBuilder<TEntity> Hours(int from, int to)
    {
        _startHour = Math.Clamp(from, 0, 23);
        _endHour = Math.Clamp(to, _startHour + 1, 24);
        return this;
    }

    /// <summary>Slot size in minutes (30 by default): the grid and the step when dragging or stretching an appointment.</summary>
    public CalendarBuilder<TEntity> Slots(int minutes)
    {
        _slotMinutes = minutes is 5 or 10 or 15 or 20 or 30 or 60 or 120 ? minutes : 30;
        return this;
    }

    internal PageLayout ToLayout()
    {
        var common = Common("calendar");
        if (_start is null)
            throw new InvalidOperationException("A calendar page needs Start(...): the field with the start of each appointment.");
        return Layout(calendar: new CalendarLayout(common, _start, _startTime, _end, _duration, _resource, _view, _startHour, _endHour, _slotMinutes));
    }
}

/// <summary>Declares a kanban: the column field, what each card shows, per-column limits and the order.</summary>
public sealed class KanbanBuilder<TEntity> : PlanningBuilder<TEntity, KanbanBuilder<TEntity>> where TEntity : TableEntity
{
    private PropertyInfo? _column;
    private PropertyInfo? _subtitle;
    private PropertyInfo? _order;
    private readonly List<FieldBuilder> _badges = [];
    private readonly List<object> _columns = [];
    private readonly Dictionary<object, int> _limits = [];

    internal KanbanBuilder() { }

    /// <summary>
    /// Column field: an enum (one column per value, in order) or a field with <c>[TableRelation]</c> (one column per row
    /// of the related table). Required.
    /// </summary>
    public KanbanBuilder<TEntity> Column<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _column = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>Only these columns, in this order (the enum values or the keys of the related table).</summary>
    public KanbanBuilder<TEntity> Columns(params object[] values)
    {
        _columns.Clear();
        _columns.AddRange(values);
        return this;
    }

    /// <summary>Card limit of a column (a board's WIP limit): the header shows it and a full column accepts no more.</summary>
    public KanbanBuilder<TEntity> Limit(object column, int cards)
    {
        _limits[column] = Math.Max(1, cards);
        return this;
    }

    /// <summary>Field written in small print under the title (a code, a customer).</summary>
    public KanbanBuilder<TEntity> Subtitle<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _subtitle = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>Field rendered as a badge in the card header (a status, a priority).</summary>
    public FieldBuilder Badge<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        field.Control(FieldControl.Badge);
        _badges.Add(field);
        return field;
    }

    /// <summary>
    /// Integer field with the card's position in its column: cards are sorted by it and, when one is dropped, the cards
    /// of its column are renumbered (10, 20, 30…). Without it, the order is <c>OrderBy</c>'s and is not saved.
    /// </summary>
    public KanbanBuilder<TEntity> Order<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _order = ExpressionHelper.Property(selector);
        return this;
    }

    internal PageLayout ToLayout()
    {
        var common = Common("kanban");
        if (_column is null)
            throw new InvalidOperationException("A kanban page needs Column(...): the field whose values are the columns.");
        return Layout(kanban: new KanbanLayout(common, _column, [.. _columns], new Dictionary<object, int>(_limits), _subtitle,
            [.. _badges.Select(b => b.ToLayout().ToReadOnly())], _order));
    }
}

/// <summary>Declares a Gantt: each task's start, end and progress, hierarchy, dependencies and scale.</summary>
public sealed class GanttBuilder<TEntity> : PlanningBuilder<TEntity, GanttBuilder<TEntity>> where TEntity : TableEntity
{
    private PropertyInfo? _start;
    private PropertyInfo? _end;
    private PropertyInfo? _progress;
    private PropertyInfo? _key;
    private PropertyInfo? _parent;
    private GanttLinkLayout? _links;
    private GanttScale _scale = GanttScale.Day;
    private bool _createLinks;
    private bool _deleteLinks;

    internal GanttBuilder() { }

    /// <summary>Start of the task (<see cref="DateOnly"/>, <see cref="DateTime"/> or <see cref="DateTimeOffset"/>). Required.</summary>
    public GanttBuilder<TEntity> Start<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _start = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>End of the task, of the same type as the start (the whole day included if it is <see cref="DateOnly"/>). Required.</summary>
    public GanttBuilder<TEntity> End<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _end = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>Progress as a percentage (a number from 0 to 100); dragging the bar's fill changes it.</summary>
    public GanttBuilder<TEntity> Progress<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _progress = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>Field that identifies the task for the parent and dependencies; by default, the primary key if it has a single field.</summary>
    public GanttBuilder<TEntity> Key<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _key = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>Field with the parent task (of the key's type, nullable): tasks with children are collapsible summaries.</summary>
    public GanttBuilder<TEntity> Parent<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _parent = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>
    /// Dependencies from a link table: each row is an arrow (finish to start) from the task whose key equals
    /// <paramref name="from"/> to the one that equals <paramref name="to"/>. Both fields have the key field's type.
    /// </summary>
    public GanttBuilder<TEntity> Links<TLink>(Expression<Func<TLink, object?>> from, Expression<Func<TLink, object?>> to) where TLink : TableEntity
    {
        _links = new GanttLinkLayout(typeof(TLink), ExpressionHelper.Property(from), ExpressionHelper.Property(to));
        return this;
    }

    /// <summary>Scale it opens with (days by default); the user changes it in the toolbar.</summary>
    public GanttBuilder<TEntity> Scale(GanttScale scale) { _scale = scale; return this; }

    /// <summary>Separately: moving and stretching bars (<paramref name="dates"/>) and creating or deleting dependencies (<paramref name="links"/>).</summary>
    public GanttBuilder<TEntity> Editable(bool dates, bool links)
    {
        EditableValue = dates;
        _createLinks = links;
        _deleteLinks = links;
        return this;
    }

    internal PageLayout ToLayout()
    {
        var common = Common("Gantt");
        if (_start is null || _end is null)
            throw new InvalidOperationException("A Gantt page needs Start(...) and End(...): the dates of each task.");
        return Layout(gantt: new GanttLayout(common, _start, _end, _progress, _key, _parent, _links, _scale,
            _createLinks && _links is not null, _deleteLinks && _links is not null));
    }
}

/// <summary>What the three declarations share: title, fields, color, fixed filters, maximum rows and whether it is editable.</summary>
public sealed record PlanningCommon(
    PropertyInfo Title,
    IReadOnlyList<PageFieldLayout> Fields,
    PropertyInfo? Color,
    IReadOnlyList<WidgetFilter> Filters,
    int MaxRows,
    bool Editable);

/// <summary>Result of a calendar's <c>Build</c>.</summary>
public sealed record CalendarLayout(
    PlanningCommon Common,
    PropertyInfo Start,
    PropertyInfo? StartTime,
    PropertyInfo? End,
    PropertyInfo? Duration,
    PropertyInfo? Resource,
    CalendarView View,
    int StartHour,
    int EndHour,
    int SlotMinutes);

/// <summary>Result of a kanban's <c>Build</c>.</summary>
public sealed record KanbanLayout(
    PlanningCommon Common,
    PropertyInfo Column,
    IReadOnlyList<object> Columns,
    IReadOnlyDictionary<object, int> Limits,
    PropertyInfo? Subtitle,
    IReadOnlyList<PageFieldLayout> Badges,
    PropertyInfo? Order);

/// <summary>Result of a Gantt's <c>Build</c>.</summary>
public sealed record GanttLayout(
    PlanningCommon Common,
    PropertyInfo Start,
    PropertyInfo End,
    PropertyInfo? Progress,
    PropertyInfo? Key,
    PropertyInfo? Parent,
    GanttLinkLayout? Links,
    GanttScale Scale,
    bool CreateLinks,
    bool DeleteLinks);

/// <summary>A Gantt's dependencies read from a separate table: source and target by the task key.</summary>
public sealed record GanttLinkLayout(Type LinkTable, PropertyInfo From, PropertyInfo To);
