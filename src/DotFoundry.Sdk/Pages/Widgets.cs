using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>Tipos de widget de un Role Center. Cada uno lo pinta un componente del motor de UI.</summary>
public enum WidgetKind
{
    /// <summary>Indicador: un recuento o una suma que, al pulsarlo, abre la lista filtrada.</summary>
    Cue,
    /// <summary>Lista resumida: las primeras filas de una tabla con unas columnas, con la ficha al pulsar una fila.</summary>
    List,
    /// <summary>Gráfico: filas agrupadas por un campo, contadas o sumadas.</summary>
    Chart,
    /// <summary>Enlaces rápidos a páginas o direcciones.</summary>
    Links,
    /// <summary>Un valor que calcula la extensión en C# (<see cref="ValueWidget{T}"/>), con o sin comparación con otro periodo.</summary>
    Value,
}

/// <summary>Qué se calcula sobre las filas de un indicador o de cada grupo de un gráfico.</summary>
public enum WidgetAggregate
{
    Count,
    Sum,
}

/// <summary>Cómo se dibuja un gráfico.</summary>
public enum ChartKind
{
    Bar,
    HorizontalBar,
    Pie,
    Donut,
    /// <summary>Una línea por serie; pensado para la evolución por periodo.</summary>
    Line,
    /// <summary>Como la línea, con el área rellena (apilada si hay series).</summary>
    Area,
    /// <summary>Barras con las series apiladas.</summary>
    StackedBar,
}

/// <summary>Tramo de tiempo para agrupar o acotar por una fecha. Las semanas empiezan el lunes; los cortes, en la zona horaria del usuario.</summary>
public enum DatePeriod
{
    Day,
    Week,
    Month,
    Quarter,
    Year,
}

/// <summary>Con qué periodo se compara un indicador.</summary>
public enum Comparison
{
    /// <summary>El periodo inmediatamente anterior (el mes pasado frente a este).</summary>
    PreviousPeriod,
    /// <summary>El mismo periodo del año anterior (noviembre del año pasado frente a este noviembre).</summary>
    SamePeriodLastYear,
}

/// <summary>Qué dirección de cambio es buena: la variación sale en verde si va hacia ahí y en rojo si va al revés.</summary>
public enum Better
{
    Higher,
    Lower,
}

/// <summary>
/// Operadores de los filtros fijos de un widget. Son los mismos nombres que los filtros de las listas, de modo que el
/// runtime los traduce por nombre y el indicador abre la lista con ese mismo filtro puesto.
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
    /// <summary>Un periodo relativo a hoy: <c>Value</c> es el nombre (<c>Today</c>, <c>ThisWeek</c>, <c>LastMonth</c>…).</summary>
    DateIs,
    /// <summary>En los últimos N: <c>Value</c> la cantidad y <c>ValueEnd</c> la unidad (<c>Days</c>, <c>Weeks</c>, <c>Months</c>…).</summary>
    InLast,
    /// <summary>
    /// Un filtro con la sintaxis de filtros en <c>Value</c> (<c>Open|Pending</c>, <c>&lt;t</c>, <c>-CM..CM</c>,
    /// <c>&lt;&gt;''</c>); las fechas relativas se resuelven cada vez que se calcula el widget.
    /// </summary>
    Matches,
}

/// <summary>
/// Base de todo widget de un Role Center. Un widget es una clase C# con atributos, como una página: se identifica por su
/// nombre completo de tipo, lleva <c>[Caption]</c> y cualquier extensión puede declarar los suyos. El catálogo de widgets
/// del tenant es la unión de los declarados por las extensiones instaladas, y cada usuario elige cuáles tener en su inicio.
/// </summary>
public abstract class Widget
{
    public abstract WidgetKind Kind { get; }

    /// <summary>Tabla sobre la que trabaja el widget, o null si no lee datos (enlaces).</summary>
    public virtual Type? EntityType => null;

    /// <summary>Ejecuta <c>Build</c> y devuelve la declaración; la llama el compilador de metadatos.</summary>
    public abstract WidgetLayout BuildLayout();
}

/// <summary>Indicador: un número grande (recuento de filas o suma de un campo, con filtros fijos) que abre la lista filtrada.</summary>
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

/// <summary>Lista resumida: las primeras filas de una tabla, con la ficha al pulsar una fila y la lista completa en «View all».</summary>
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

/// <summary>Gráfico: las filas agrupadas por un campo y contadas o sumadas; pulsar un tramo abre la lista filtrada por ese grupo.</summary>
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

/// <summary>Enlaces rápidos: páginas de la plataforma o direcciones.</summary>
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
/// Widget de valor: una cifra que calcula la extensión en C#, con el tipo declarado (<c>int</c>, <c>long</c>,
/// <c>decimal</c>, <c>double</c> o <c>TimeSpan</c>; DF0325) y comprobado por el compilador de C#, como un <c>computed</c>
/// de Vue. <see cref="ComputeAsync"/> recibe el periodo que toca (<see cref="ValueWidgetBuilder.Period"/>) y corre dentro de
/// una transacción que se revierte; con <see cref="ValueWidgetBuilder.Compare"/> se llama también con el periodo anterior.
/// </summary>
public abstract class ValueWidget<T> : Widget where T : struct
{
    public override WidgetKind Kind => WidgetKind.Value;

    /// <summary>El valor del periodo; <paramref name="period"/> abarca todo el tiempo si el widget no declara periodo.</summary>
    protected abstract Task<T> ComputeAsync(IDataContext data, WidgetPeriod period, CancellationToken cancellationToken);

    protected virtual void Build(ValueWidgetBuilder value) { }

    public override WidgetLayout BuildLayout()
    {
        var builder = new ValueWidgetBuilder();
        Build(builder);
        return builder.ToLayout(typeof(T));
    }

    /// <summary>Lo llama el runtime; devuelve el valor ya convertido a <c>decimal</c> (un <c>TimeSpan</c>, en segundos).</summary>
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
/// El tramo de tiempo que calcula un <see cref="ValueWidget{T}"/>: de <see cref="Start"/> (incluido) a <see cref="End"/>
/// (excluido), como instantes UTC de los cortes en la zona horaria del usuario. <see cref="StartDate"/> y
/// <see cref="EndDate"/> son las mismas fronteras como fechas, para los campos <c>DateOnly</c>. Sin periodo declarado
/// (<see cref="IsAll"/>), abarca todo el tiempo.
/// </summary>
public sealed record WidgetPeriod(DateTimeOffset Start, DateTimeOffset End, DateOnly StartDate, DateOnly EndDate, DatePeriod? Kind)
{
    public bool IsAll => Kind is null;

    public static WidgetPeriod All { get; } = new(DateTimeOffset.MinValue, DateTimeOffset.MaxValue, DateOnly.MinValue, DateOnly.MaxValue, null);

    /// <summary>Si un instante cae dentro del tramo.</summary>
    public bool Contains(DateTimeOffset instant) => instant >= Start && instant < End;

    /// <summary>Si una fecha cae dentro del tramo.</summary>
    public bool Contains(DateOnly date) => date >= StartDate && date < EndDate;
}

/// <summary>Lo común a los widgets que leen una tabla: filtros fijos y la página que abren.</summary>
public abstract class DataWidgetBuilder<TEntity, TBuilder> where TEntity : TableEntity where TBuilder : DataWidgetBuilder<TEntity, TBuilder>
{
    private protected readonly List<WidgetFilter> Filters = [];
    private protected Type? OpensPageType;
    private protected string? OpensHref;
    private protected string? IconName;

    /// <summary>Filtro fijo sobre un campo; un indicador lo lleva también a la lista que abre.</summary>
    public TBuilder Where<TValue>(Expression<Func<TEntity, TValue>> field, FilterOperator op, object? value = null, object? valueEnd = null)
    {
        Filters.Add(new WidgetFilter(ExpressionHelper.Property(field), op, value, valueEnd));
        return (TBuilder)this;
    }

    /// <summary>
    /// Filtro fijo con la sintaxis de filtros: <c>Where(t =&gt; t.DueDate, "&lt;t")</c> (vencidas),
    /// <c>Where(t =&gt; t.State, "Open|Pending")</c>. El compilador lo valida contra el tipo del campo (DF0082).
    /// </summary>
    public TBuilder Where<TValue>(Expression<Func<TEntity, TValue>> field, string filter)
        => Where(field, FilterOperator.Matches, filter);

    /// <summary>Lista que se abre al pulsar; por defecto, la primera lista de la tabla.</summary>
    public TBuilder OpensPage<TPage>() where TPage : ListPage<TEntity>
    {
        OpensPageType = typeof(TPage);
        OpensHref = null;
        return (TBuilder)this;
    }

    /// <summary>Dirección que se abre al pulsar, para lo que no es una página declarativa (el panel <c>/jobs</c>, una web externa).</summary>
    public TBuilder OpensUrl(string href)
    {
        OpensHref = href;
        OpensPageType = null;
        return (TBuilder)this;
    }

    /// <summary>Icono de Lucide (<c>users</c>, <c>wallet</c>…) que acompaña al widget.</summary>
    public TBuilder Icon(string name)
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

    /// <summary>Cuenta las filas que cumplen los filtros (es lo que hace si no se dice nada).</summary>
    public CueBuilder<TEntity> Count() { _aggregate = WidgetAggregate.Count; _value = null; return this; }

    /// <summary>Suma un campo numérico de las filas que cumplen los filtros.</summary>
    public CueBuilder<TEntity> Sum<TValue>(Expression<Func<TEntity, TValue>> field)
    {
        _aggregate = WidgetAggregate.Sum;
        _value = ExpressionHelper.Property(field);
        return this;
    }

    /// <summary>Formato .NET del número (<c>N0</c>, <c>C2</c>).</summary>
    public CueBuilder<TEntity> Format(string format) { _format = format; return this; }

    /// <summary>Texto corto bajo la cifra.</summary>
    public CueBuilder<TEntity> Description(string text) { _description = text; return this; }

    /// <summary>
    /// Cuenta (o suma) solo las filas del periodo actual según una fecha: <c>Period(d =&gt; d.DecidedAt, DatePeriod.Month)</c>
    /// es «este mes». Pulsar el indicador abre la lista con ese tramo puesto. El campo tiene que ser una fecha (DF0323).
    /// </summary>
    public CueBuilder<TEntity> Period<TValue>(Expression<Func<TEntity, TValue>> date, DatePeriod period)
    {
        _periodField = ExpressionHelper.Property(date);
        _period = period;
        return this;
    }

    /// <summary>Muestra la variación frente a otro periodo, en verde o en rojo según <paramref name="better"/>. Exige <see cref="Period"/> (DF0324).</summary>
    public CueBuilder<TEntity> Compare(Comparison comparison = Comparison.PreviousPeriod, Better better = Better.Higher)
    {
        _compare = comparison;
        _better = better;
        return this;
    }

    /// <summary>
    /// Convierte la cifra en una tasa: lo que cumple además los filtros de <paramref name="numerator"/> entre el total
    /// (<c>Rate(r =&gt; r.Where(d =&gt; d.Result, "Approved"))</c> es la tasa de aprobación). Se muestra como porcentaje.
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

    /// <summary>Cuántas filas se muestran (de 1 a 50; 5 por defecto).</summary>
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

    /// <summary>Campo por el que se agrupan las filas (un enumerado, un texto, un sí/no).</summary>
    public ChartBuilder<TEntity> GroupBy<TValue>(Expression<Func<TEntity, TValue>> field)
    {
        _groupBy = ExpressionHelper.Property(field);
        _period = null;
        return this;
    }

    /// <summary>
    /// Agrupa por periodos de una fecha (día, semana, mes, trimestre o año), los últimos <see cref="Periods"/> hasta el
    /// actual, con 0 en los que no tienen filas. El campo tiene que ser una fecha (DF0323).
    /// </summary>
    public ChartBuilder<TEntity> GroupBy<TValue>(Expression<Func<TEntity, TValue>> date, DatePeriod period)
    {
        _groupBy = ExpressionHelper.Property(date);
        _period = period;
        return this;
    }

    /// <summary>Cuántos periodos se dibujan, terminando en el actual (12 por defecto, de 1 a 60).</summary>
    public ChartBuilder<TEntity> Periods(int count)
    {
        _periods = Math.Clamp(count, 1, WidgetDefaults.MaxPeriods);
        return this;
    }

    /// <summary>Segunda agrupación: una serie por valor del campo (barras apiladas, una línea por valor). No vale en tarta ni anillo (DF0324).</summary>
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

    /// <summary>Formato .NET de los valores en la información emergente.</summary>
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

    /// <summary>Enlace a una página declarativa (una lista, o una ficha que abre un registro nuevo).</summary>
    public LinksBuilder Page<TPage>(string? caption = null, string? icon = null, string? description = null) where TPage : PageDefinition
    {
        _links.Add(new WidgetLink(typeof(TPage), null, caption, icon, description));
        return this;
    }

    /// <summary>Enlace a una dirección de la plataforma (el panel <c>/jobs</c>) o externa.</summary>
    public LinksBuilder Url(string href, string caption, string? icon = null, string? description = null)
    {
        _links.Add(new WidgetLink(null, href, caption, icon, description));
        return this;
    }

    public LinksBuilder Icon(string name) { _icon = name; return this; }

    internal WidgetLayout ToLayout() => new(WidgetKind.Links, [], null, null, _icon)
    {
        Links = _links,
        DefaultColumnSpan = 3,
        DefaultRowSpan = 7,
    };
}

/// <summary>Los filtros que se añaden al numerador de una tasa (<see cref="CueBuilder{TEntity}.Rate"/>).</summary>
public sealed class RateBuilder<TEntity> where TEntity : TableEntity
{
    internal List<WidgetFilter> Filters { get; } = [];

    internal RateBuilder() { }

    public RateBuilder<TEntity> Where<TValue>(Expression<Func<TEntity, TValue>> field, FilterOperator op, object? value = null, object? valueEnd = null)
    {
        Filters.Add(new WidgetFilter(ExpressionHelper.Property(field), op, value, valueEnd));
        return this;
    }

    /// <summary>Filtro con la sintaxis de filtros (<c>"Approved"</c>, <c>"Open|Pending"</c>).</summary>
    public RateBuilder<TEntity> Where<TValue>(Expression<Func<TEntity, TValue>> field, string filter)
        => Where(field, FilterOperator.Matches, filter);
}

/// <summary>Cómo se presenta un <see cref="ValueWidget{T}"/>: periodo, comparación, formato y a dónde lleva.</summary>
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

    /// <summary>Calcula el periodo actual (este mes, esta semana…) en lugar de todo el tiempo.</summary>
    public ValueWidgetBuilder Period(DatePeriod period) { _period = period; return this; }

    /// <summary>Muestra la variación frente a otro periodo. Exige <see cref="Period"/> (DF0324).</summary>
    public ValueWidgetBuilder Compare(Comparison comparison = Comparison.PreviousPeriod, Better better = Better.Higher)
    {
        _compare = comparison;
        _better = better;
        return this;
    }

    /// <summary>Formato .NET del número (<c>N0</c>, <c>P1</c>); un <c>TimeSpan</c> sin formato se escribe como duración.</summary>
    public ValueWidgetBuilder Format(string format) { _format = format; return this; }

    public ValueWidgetBuilder Description(string text) { _description = text; return this; }

    public ValueWidgetBuilder Icon(string name) { _icon = name; return this; }

    /// <summary>
    /// Tabla que lee el cálculo: el widget solo se ofrece y se pinta a quien puede leerla (el código de extensión no pasa por
    /// los permisos, así que es lo que evita enseñar una cifra de datos que el usuario no ve).
    /// </summary>
    public ValueWidgetBuilder Reads<TEntity>() where TEntity : TableEntity { _reads.Add(typeof(TEntity)); return this; }

    /// <summary>Página que se abre al pulsar la cifra.</summary>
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
    /// <summary>Periodos de un gráfico por fecha si no se dice otra cosa.</summary>
    public const int Periods = 12;
    public const int MaxPeriods = 60;
    /// <summary>Series de un gráfico: las de más peso; el resto se suma en «Other».</summary>
    public const int MaxSeries = 8;
}

/// <summary>Filtro fijo de un widget: propiedad, operador y valor (del tipo del campo o su texto).</summary>
public sealed record WidgetFilter(PropertyInfo Property, FilterOperator Operator, object? Value = null, object? ValueEnd = null);

/// <summary>Un enlace rápido: a una página por su tipo o a una dirección.</summary>
public sealed record WidgetLink(Type? PageType, string? Href, string? Caption, string? Icon, string? Description);

/// <summary>Resultado inmutable de <c>Build</c> de un widget: lo que el runtime consulta y el motor de UI pinta.</summary>
public sealed record WidgetLayout(WidgetKind Kind, IReadOnlyList<WidgetFilter> Filters, Type? OpensPageType, string? OpensHref, string? Icon)
{
    public WidgetAggregate Aggregate { get; init; } = WidgetAggregate.Count;
    /// <summary>Campo sumado cuando <see cref="Aggregate"/> es <see cref="WidgetAggregate.Sum"/>.</summary>
    public PropertyInfo? ValueProperty { get; init; }
    public PropertyInfo? GroupBy { get; init; }
    /// <summary>Si el gráfico agrupa <see cref="GroupBy"/> por periodos de fecha, cuáles.</summary>
    public DatePeriod? GroupPeriod { get; init; }
    /// <summary>Cuántos periodos dibuja un gráfico por fecha, terminando en el actual.</summary>
    public int Periods { get; init; } = WidgetDefaults.Periods;
    /// <summary>Segunda agrupación del gráfico: una serie por valor.</summary>
    public PropertyInfo? SeriesBy { get; init; }
    /// <summary>La fecha que acota un indicador al periodo actual (<see cref="Period"/>).</summary>
    public PropertyInfo? PeriodProperty { get; init; }
    /// <summary>El periodo actual de un indicador o de un widget de valor.</summary>
    public DatePeriod? Period { get; init; }
    public Comparison? Compare { get; init; }
    public Better Better { get; init; } = Better.Higher;
    /// <summary>Filtros del numerador si el indicador es una tasa.</summary>
    public IReadOnlyList<WidgetFilter>? RateFilters { get; init; }
    /// <summary>El tipo que devuelve un <see cref="ValueWidget{T}"/>.</summary>
    public Type? ValueType { get; init; }
    /// <summary>Tablas que tiene que poder leer quien ve un widget de valor.</summary>
    public IReadOnlyList<Type> Reads { get; init; } = [];
    public ChartKind Chart { get; init; } = ChartKind.Bar;
    public string? Format { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<PageFieldLayout> Columns { get; init; } = [];
    public PropertyInfo? OrderBy { get; init; }
    public bool OrderDescending { get; init; }
    public int Take { get; init; } = WidgetDefaults.ListRows;
    public IReadOnlyList<WidgetLink> Links { get; init; } = [];
    /// <summary>Tamaño con el que el widget entra en un Role Center si no se dice otro (columnas de 12, filas del grid).</summary>
    public int DefaultColumnSpan { get; init; } = 3;
    public int DefaultRowSpan { get; init; } = 3;
}
