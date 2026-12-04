using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

// Punto 5 (15/10/2026): calendario, kanban y Gantt como tipos de página declarados con el SDK, igual que DiagramPage<T>.
// Se pintan con componentes de Blazor Blueprint (BbScheduler, BbSortable, BbGantt); cada cambio que hace el usuario
// (mover una cita, pasar una tarjeta de columna, estirar una barra) valida el campo como la ficha y guarda la fila.

/// <summary>Vista con la que se abre un calendario.</summary>
public enum CalendarView
{
    Day,
    Week,
    /// <summary>De lunes a viernes.</summary>
    WorkWeek,
    Month,
}

/// <summary>Cuánto tiempo ocupa cada columna del Gantt al abrirlo.</summary>
public enum GanttScale
{
    Day,
    Week,
    Month,
    Quarter,
}

/// <summary>
/// Página de calendario: cada fila es una cita con inicio y fin (o duración), en vistas de día, semana y mes y, si se
/// declara <see cref="CalendarBuilder{TEntity}.Resource{TValue}"/>, con un carril por recurso. Arrastrar una cita cambia su
/// fecha (y su recurso) y estirarla su fin, validando los campos como la ficha; doble clic abre la ficha y un hueco crea
/// una fila nueva con esa fecha.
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
/// Página de kanban: una columna por valor de un campo (un enumerado o una relación) y una tarjeta por fila. Pasar una
/// tarjeta a otra columna valida y guarda ese campo, como si se cambiara en la ficha; con <see cref="KanbanBuilder{TEntity}.Order{TValue}"/>
/// también se guarda su orden dentro de la columna.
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
/// Página de Gantt: una barra por fila entre su inicio y su fin, con su avance, jerarquía por un campo padre y dependencias
/// leídas de una tabla de enlaces. Arrastrar o estirar una barra cambia las fechas (y el avance, si se declara); con
/// <see cref="GanttBuilder{TEntity}.Editable(bool, bool)"/> las dependencias se crean arrastrando de una barra a otra.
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
    /// <summary>Filas que lee como máximo un calendario por periodo visible, un Gantt o cada columna de un kanban.</summary>
    public const int MaxRows = 200;

    /// <summary>Tope absoluto de filas de una de estas páginas (no se paginan).</summary>
    public const int MaxRowsLimit = 1000;
}

/// <summary>Lo común a calendario, kanban y Gantt: título, campos, color, filtros fijos, ficha y FactBoxes.</summary>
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

    /// <summary>Campo que da título a cada cita, tarjeta o tarea. Obligatorio.</summary>
    public TSelf Title<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        TitleProperty = ExpressionHelper.Property(selector);
        return Self;
    }

    /// <summary>Un campo más que se enseña con el título, con el control que toque (<c>Control(FieldControl.Badge)</c>…).</summary>
    public FieldBuilder Field<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        FieldList.Add(field);
        return field;
    }

    /// <summary>
    /// Campo que da color a cada elemento: el <see cref="FieldStyle"/> de su valor, por el <see cref="StyleAttribute"/> del
    /// miembro del enumerado o, en un booleano, favorable si es cierto. Los colores son los del tema.
    /// </summary>
    public TSelf Color<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        ColorProperty = ExpressionHelper.Property(selector);
        return Self;
    }

    /// <summary>Filtro fijo sobre las filas, con los mismos operadores que los widgets.</summary>
    public TSelf Where<TValue>(Expression<Func<TEntity, TValue>> field, FilterOperator op, object? value = null, object? valueEnd = null)
    {
        FilterList.Add(new WidgetFilter(ExpressionHelper.Property(field), op, value, valueEnd));
        return Self;
    }

    /// <summary>Filtro fijo con la sintaxis de filtros (<c>"&lt;&gt;Closed"</c>, <c>"t..+1M"</c>).</summary>
    public TSelf Where<TValue>(Expression<Func<TEntity, TValue>> field, string filter) => Where(field, FilterOperator.Matches, filter);

    /// <summary>Orden en que se leen las filas; por defecto, el de la clave primaria.</summary>
    public TSelf OrderBy<TValue>(Expression<Func<TEntity, TValue>> selector, bool descending = false)
    {
        OrderProperty = ExpressionHelper.Property(selector);
        OrderDescendingValue = descending;
        return Self;
    }

    /// <summary>Cuántas filas se leen como máximo (de 1 a 1000; 200 por defecto). Estas páginas no se paginan.</summary>
    public TSelf MaxRows(int count)
    {
        MaxRowsValue = Math.Clamp(count, 1, PlanningDefaults.MaxRowsLimit);
        return Self;
    }

    /// <summary>Con <c>false</c>, solo lectura: no se arrastra nada (la ficha sigue abriéndose).</summary>
    public TSelf Editable(bool editable = true)
    {
        EditableValue = editable;
        return Self;
    }

    /// <summary>Ficha que se abre con doble clic; por defecto, la primera ficha de la tabla.</summary>
    public TSelf CardPage<TPage>() where TPage : CardPage<TEntity>
    {
        CardPageType = typeof(TPage);
        return Self;
    }

    /// <summary>FactBox en el panel lateral derecho, que sigue al elemento seleccionado.</summary>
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

/// <summary>Declara un calendario: de dónde salen el inicio y el fin de cada cita, su título, color y recurso, y cómo se abre.</summary>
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
    /// Inicio de la cita: un <see cref="DateTime"/> o <see cref="DateTimeOffset"/> (en UTC) o un <see cref="DateOnly"/> (la
    /// cita ocupa el día entero). Obligatorio.
    /// </summary>
    public CalendarBuilder<TEntity> Start<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _start = ExpressionHelper.Property(selector);
        _startTime = null;
        return this;
    }

    /// <summary>Inicio en dos campos: el día (<see cref="DateOnly"/>) y la hora (<see cref="TimeOnly"/>), en la hora de la empresa (UTC).</summary>
    public CalendarBuilder<TEntity> Start<TDate, TTime>(Expression<Func<TEntity, TDate>> date, Expression<Func<TEntity, TTime>> time)
    {
        _start = ExpressionHelper.Property(date);
        _startTime = ExpressionHelper.Property(time);
        return this;
    }

    /// <summary>
    /// Fin de la cita: del mismo tipo que el inicio o, con inicio en día y hora, un <see cref="TimeOnly"/> del mismo día. Sin
    /// fin ni duración, la cita dura un hueco (<see cref="Slots"/>) o, si es de día entero, el día.
    /// </summary>
    public CalendarBuilder<TEntity> End<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _end = ExpressionHelper.Property(selector);
        _duration = null;
        return this;
    }

    /// <summary>Duración en minutos (un entero), en lugar de un campo de fin.</summary>
    public CalendarBuilder<TEntity> Duration(Expression<Func<TEntity, int>> minutes)
    {
        _duration = ExpressionHelper.Property(minutes);
        _end = null;
        return this;
    }

    /// <summary>
    /// Campo del recurso (una sala, una persona): un carril por recurso en las vistas de día y semana, y un filtro de
    /// recursos en la barra. Si el campo tiene <c>[TableRelation]</c>, los recursos son las filas de esa tabla; si es un
    /// enumerado, sus valores. Arrastrar una cita a otro carril cambia este campo.
    /// </summary>
    public CalendarBuilder<TEntity> Resource<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _resource = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>Vista con la que se abre (semana por defecto); el usuario la cambia en la barra.</summary>
    public CalendarBuilder<TEntity> View(CalendarView view) { _view = view; return this; }

    /// <summary>Horas que enseñan las vistas de día y semana (de 8 a 18 por defecto).</summary>
    public CalendarBuilder<TEntity> Hours(int from, int to)
    {
        _startHour = Math.Clamp(from, 0, 23);
        _endHour = Math.Clamp(to, _startHour + 1, 24);
        return this;
    }

    /// <summary>Tamaño del hueco en minutos (30 por defecto): la rejilla y el paso al arrastrar o estirar una cita.</summary>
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

/// <summary>Declara un kanban: el campo de las columnas, qué lleva cada tarjeta, límites por columna y el orden.</summary>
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
    /// Campo de las columnas: un enumerado (una columna por valor, en su orden) o un campo con <c>[TableRelation]</c> (una
    /// columna por fila de la tabla relacionada). Obligatorio.
    /// </summary>
    public KanbanBuilder<TEntity> Column<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _column = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>Solo estas columnas, en este orden (los valores del enumerado o las claves de la tabla relacionada).</summary>
    public KanbanBuilder<TEntity> Columns(params object[] values)
    {
        _columns.Clear();
        _columns.AddRange(values);
        return this;
    }

    /// <summary>Límite de tarjetas de una columna (el WIP de un tablero): la cabecera lo enseña y una columna llena no admite más.</summary>
    public KanbanBuilder<TEntity> Limit(object column, int cards)
    {
        _limits[column] = Math.Max(1, cards);
        return this;
    }

    /// <summary>Campo que se escribe en pequeño bajo el título (un código, un cliente).</summary>
    public KanbanBuilder<TEntity> Subtitle<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _subtitle = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>Campo que se pinta como insignia en la cabecera de la tarjeta (un estado, una prioridad).</summary>
    public FieldBuilder Badge<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        field.Control(FieldControl.Badge);
        _badges.Add(field);
        return field;
    }

    /// <summary>
    /// Campo entero con la posición de la tarjeta en su columna: las tarjetas se ordenan por él y, al soltar una, se
    /// renumeran las de su columna (10, 20, 30…). Sin él, el orden es el de <c>OrderBy</c> y no se guarda.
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

/// <summary>Declara un Gantt: inicio, fin y avance de cada tarea, jerarquía, dependencias y escala.</summary>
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

    /// <summary>Inicio de la tarea (<see cref="DateOnly"/>, <see cref="DateTime"/> o <see cref="DateTimeOffset"/>). Obligatorio.</summary>
    public GanttBuilder<TEntity> Start<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _start = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>Fin de la tarea, del mismo tipo que el inicio (un día entero incluido si es <see cref="DateOnly"/>). Obligatorio.</summary>
    public GanttBuilder<TEntity> End<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _end = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>Avance en porcentaje (un número de 0 a 100); arrastrar el relleno de la barra lo cambia.</summary>
    public GanttBuilder<TEntity> Progress<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _progress = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>Campo que identifica la tarea para el padre y las dependencias; por defecto, la clave primaria si tiene un solo campo.</summary>
    public GanttBuilder<TEntity> Key<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _key = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>Campo con la tarea padre (del tipo de la clave, anulable): las tareas con hijos son resúmenes que se pliegan.</summary>
    public GanttBuilder<TEntity> Parent<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        _parent = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>
    /// Dependencias desde una tabla de enlaces: cada fila es una flecha (fin a inicio) de la tarea cuya clave vale
    /// <paramref name="from"/> a la que vale <paramref name="to"/>. Los dos campos tienen el tipo del campo clave.
    /// </summary>
    public GanttBuilder<TEntity> Links<TLink>(Expression<Func<TLink, object?>> from, Expression<Func<TLink, object?>> to) where TLink : TableEntity
    {
        _links = new GanttLinkLayout(typeof(TLink), ExpressionHelper.Property(from), ExpressionHelper.Property(to));
        return this;
    }

    /// <summary>Escala con la que se abre (días por defecto); el usuario la cambia en la barra.</summary>
    public GanttBuilder<TEntity> Scale(GanttScale scale) { _scale = scale; return this; }

    /// <summary>Por separado: mover y estirar barras (<paramref name="dates"/>) y crear o borrar dependencias (<paramref name="links"/>).</summary>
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

/// <summary>Lo que comparten las tres declaraciones: título, campos, color, filtros fijos, máximo de filas y si se puede editar.</summary>
public sealed record PlanningCommon(
    PropertyInfo Title,
    IReadOnlyList<PageFieldLayout> Fields,
    PropertyInfo? Color,
    IReadOnlyList<WidgetFilter> Filters,
    int MaxRows,
    bool Editable);

/// <summary>Resultado de <c>Build</c> de un calendario.</summary>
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

/// <summary>Resultado de <c>Build</c> de un kanban.</summary>
public sealed record KanbanLayout(
    PlanningCommon Common,
    PropertyInfo Column,
    IReadOnlyList<object> Columns,
    IReadOnlyDictionary<object, int> Limits,
    PropertyInfo? Subtitle,
    IReadOnlyList<PageFieldLayout> Badges,
    PropertyInfo? Order);

/// <summary>Resultado de <c>Build</c> de un Gantt.</summary>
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

/// <summary>Las dependencias de un Gantt leídas de una tabla aparte: origen y destino por la clave de la tarea.</summary>
public sealed record GanttLinkLayout(Type LinkTable, PropertyInfo From, PropertyInfo To);
