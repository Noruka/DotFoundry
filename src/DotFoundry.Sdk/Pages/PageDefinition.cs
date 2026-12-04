using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>
/// Tipo de página. Lista y ficha son páginas completas; <see cref="FactBox"/> y <see cref="ListPart"/> son subpáginas:
/// no se abren solas, se colocan dentro de otra página con
/// <c>Part</c> (en el contenido) o <c>FactBox</c> (en el panel lateral derecho). <see cref="Diagram"/> es una página completa
/// que pinta las filas de una tabla como nodos de un diagrama (<see cref="DiagramPage{TNode}"/>). Document llega después.
/// </summary>
public enum PageKind { List, Card, FactBox, ListPart, Diagram, Api, Calendar, Kanban, Gantt,
    /// <summary>Asistente paso a paso (<see cref="WizardPage{TState}"/>, 03/12/2026).</summary>
    Wizard,
    /// <summary>Diario: líneas que se escriben directamente, por lote (<see cref="WorksheetPage{TLine}"/>, 03/12/2026).</summary>
    Worksheet }

/// <summary>Dónde se coloca una subpágina dentro de su página anfitriona.</summary>
public enum PartArea
{
    /// <summary>En el contenido, debajo de los grupos de la ficha (las líneas de un documento).</summary>
    Content,
    /// <summary>En el panel lateral derecho, plegable.</summary>
    FactBox,
    /// <summary>En el panel lateral izquierdo, plegable (25/11/2026; <c>page.Start(...)</c>).</summary>
    Start,
}

/// <summary>Base de las páginas: una clase C# que declara qué campos de una tabla se muestran y cómo.</summary>
public abstract class PageDefinition
{
    public abstract PageKind Kind { get; }
    public abstract Type EntityType { get; }

    /// <summary>Ejecuta <c>Build</c> y devuelve la declaración; la llama el compilador de metadatos, no el código de negocio.</summary>
    public abstract PageLayout BuildLayout();
}

/// <summary>Página de lista: columnas sobre un Data Grid, con la ficha a la que se abre cada fila.</summary>
public abstract class ListPage<TEntity> : PageDefinition where TEntity : TableEntity
{
    public override PageKind Kind => PageKind.List;
    public override Type EntityType => typeof(TEntity);

    protected abstract void Build(ListBuilder<TEntity> list);

    public override PageLayout BuildLayout()
    {
        var builder = new ListBuilder<TEntity>();
        Build(builder);
        return builder.ToLayout();
    }
}

/// <summary>
/// Subpágina de lista: las mismas columnas y ficha que una lista, pero se muestra dentro de
/// otra página, filtrada por los campos que la enlazan con el registro anfitrión (<c>Part&lt;T&gt;().Link(...)</c>). Un
/// registro nuevo creado desde ella hereda los valores del enlace. Sin categoría de uso: no se busca con Ctrl+K.
/// </summary>
public abstract class ListPartPage<TEntity> : ListPage<TEntity> where TEntity : TableEntity
{
    public override PageKind Kind => PageKind.ListPart;
}

/// <summary>
/// FactBox: campos de solo lectura de un registro, pensados para el panel lateral derecho de
/// una lista o una ficha. Sobre la misma tabla que la página anfitriona muestra el registro actual; sobre otra tabla,
/// el primer registro que cumple el enlace.
/// </summary>
public abstract class FactBoxPage<TEntity> : PageDefinition where TEntity : TableEntity
{
    public override PageKind Kind => PageKind.FactBox;
    public override Type EntityType => typeof(TEntity);

    protected abstract void Build(FactBoxBuilder<TEntity> factBox);

    public override PageLayout BuildLayout()
    {
        var builder = new FactBoxBuilder<TEntity>();
        Build(builder);
        return builder.ToLayout();
    }
}

/// <summary>Página de ficha: grupos de campos sobre un formulario, con CRUD.</summary>
public abstract class CardPage<TEntity> : PageDefinition where TEntity : TableEntity
{
    public override PageKind Kind => PageKind.Card;
    public override Type EntityType => typeof(TEntity);

    protected abstract void Build(CardBuilder<TEntity> card);

    public override PageLayout BuildLayout()
    {
        var builder = new CardBuilder<TEntity>();
        Build(builder);
        return builder.ToLayout();
    }
}

/// <summary>
/// Página de una tabla de configuración (<see cref="SetupTable"/>):
/// una ficha que siempre abre la única fila (creándola si no existe), sin «New» ni «Delete», con su propia dirección
/// (<c>/crm-setup</c>). Con <c>[Page(UsageCategory.Administration)]</c> aparece en la búsqueda.
/// </summary>
public abstract class SetupPage<TEntity> : CardPage<TEntity> where TEntity : SetupTable
{
}

/// <summary>Resultado inmutable de <c>Build</c>: lo que el motor de UI pinta.</summary>
public sealed record PageLayout(
    IReadOnlyList<PageFieldLayout> Columns,
    IReadOnlyList<PageGroupLayout> Groups,
    Type? CardPageType,
    PropertyInfo? OrderBy,
    bool OrderDescending,
    PagingMode Paging = PagingMode.Pages,
    int PageSize = ListBuilderDefaults.PageSize,
    IReadOnlyList<PagePartLayout>? Parts = null,
    IReadOnlyList<PageFieldLayout>? FilterFields = null,
    CardLayout Layout = CardLayout.Cards,
    DiagramLayout? Diagram = null)
{
    /// <summary>
    /// Subpáginas colocadas en esta página (contenido y paneles), en el orden del árbol. Se derivan de
    /// <see cref="Content"/>, <see cref="Start"/> y <see cref="End"/> (<see cref="PageLayoutTree.Normalize"/>).
    /// </summary>
    public IReadOnlyList<PagePartLayout> Parts { get; init; } = Parts ?? [];

    /// <summary>El contenido de la página como árbol de elementos con nombre (25/11/2026), en el orden en que se pintan.</summary>
    public IReadOnlyList<PageElement> Content { get; init; } = [];

    /// <summary>El panel lateral izquierdo: subpáginas.</summary>
    public IReadOnlyList<PageElement> Start { get; init; } = [];

    /// <summary>El panel lateral derecho (los FactBoxes): subpáginas.</summary>
    public IReadOnlyList<PageElement> End { get; init; } = [];

    /// <summary>Campos del panel de filtros de una lista que no son columnas (las columnas siempre se pueden filtrar).</summary>
    public IReadOnlyList<PageFieldLayout> FilterFields { get; init; } = FilterFields ?? [];

    /// <summary>Vistas de una lista: filtros con nombre que el usuario elige en el panel de filtros.</summary>
    public IReadOnlyList<ListViewLayout> Views { get; init; } = [];

    /// <summary>La ficha de otra tabla que abre una fila (<c>OpensCard</c>), o null.</summary>
    public Type? OpensCard { get; init; }

    /// <summary>El campo de la fila con la clave de <see cref="OpensCard"/>.</summary>
    public PropertyInfo? OpensCardKey { get; init; }

    /// <summary>La lista que abre una fila filtrada por sus valores (<c>DrillDown</c>, 03/12/2026), o null.</summary>
    public DrillDownLayout? DrillDown { get; init; }

    /// <summary>Filtros fijos de una lista (<c>SourceTableView</c>): siempre se aplican y el usuario no los ve.</summary>
    public IReadOnlyList<WidgetFilter> TableView { get; init; } = [];

    /// <summary>Declaración de una página de calendario (<see cref="CalendarPage{TEntity}"/>).</summary>
    public CalendarLayout? Calendar { get; init; }

    /// <summary>Declaración de una página de kanban (<see cref="KanbanPage{TEntity}"/>).</summary>
    public KanbanLayout? Kanban { get; init; }

    /// <summary>Declaración de una página de Gantt (<see cref="GanttPage{TEntity}"/>).</summary>
    public GanttLayout? Gantt { get; init; }

    /// <summary>Lo común de un calendario, kanban o Gantt, o null en otra página.</summary>
    public PlanningCommon? Planning => Calendar?.Common ?? Kanban?.Common ?? Gantt?.Common;

    /// <summary>
    /// Si la fila se puede cambiar desde esta página; null, siempre. Se evalúa sobre
    /// la fila guardada: en la ficha la deja de solo lectura con <see cref="ReadOnlyMessage"/>, en «Edit list» bloquea sus
    /// celdas, y el servidor rechaza el cambio al guardar.
    /// </summary>
    public Func<object, bool>? EditableWhen { get; init; }

    /// <summary>El aviso que se muestra arriba de la ficha cuando <see cref="EditableWhen"/> la deja de solo lectura.</summary>
    public string? ReadOnlyMessage { get; init; }

    /// <summary>
    /// Mientras alguna fila mostrada lo cumpla, la página se vuelve a leer sola cada <see cref="RefreshInterval"/>
    /// (<c>RefreshWhile</c>, 15/10/2026): un paquete validándose, un entorno creándose. Null, nunca.
    /// </summary>
    public Func<object, bool>? RefreshWhen { get; init; }

    /// <summary>Cada cuánto se relee la página mientras <see cref="RefreshWhen"/> se cumple.</summary>
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(2);

    /// <summary>Si la página muestra el FactBox de adjuntos del registro (<c>Attachments()</c>).</summary>
    public bool Attachments { get; init; }

    /// <summary>Si la página muestra el FactBox del registro de cambios del registro (<c>ChangeLog()</c>, 20/11/2026).</summary>
    public bool ChangeLog { get; init; }

    /// <summary>Si la barra de totales de la lista muestra cuántas filas cumplen los filtros (<c>ShowCount()</c>).</summary>
    public bool ShowCount { get; init; }

    /// <summary>Los campos en los que busca la lupa (<c>SearchIn</c>, 03/12/2026); null: las columnas visibles.</summary>
    public IReadOnlyList<PropertyInfo>? SearchIn { get; init; }

    /// <summary>Si la lista tiene la lupa en la barra (<c>Searchable(false)</c> la quita).</summary>
    public bool Searchable { get; init; } = true;

    /// <summary>El FactBox «Preview» de una lista (<c>Preview()</c>); null si no lo tiene.</summary>
    public PreviewLayout? Preview { get; init; }

    /// <summary>En una página API (<see cref="ApiPage{TEntity}"/>), sus campos y partes; null en el resto.</summary>
    public ApiLayout? Api { get; init; }

    /// <summary>En un asistente (<see cref="WizardPage{TState}"/>), sus pasos; null en el resto.</summary>
    public WizardLayout? Wizard { get; init; }

    /// <summary>En un diario (<see cref="WorksheetPage{TLine}"/>), el lote y lo propio del diario; null en el resto.</summary>
    public WorksheetLayout? Worksheet { get; init; }
}

/// <summary>El visor de archivos de una lista: el de un campo <c>[Media]</c> de la fila o, sin campo, su primer adjunto.</summary>
public sealed record PreviewLayout(System.Reflection.PropertyInfo? Field);

/// <summary>
/// Una vista de una lista: un nombre y sus filtros con la sintaxis de filtros. Elegirla abre la lista con esos
/// filtros en la dirección (<c>/tickets?State=Open|Pending</c>), así que se puede compartir y volver atrás.
/// </summary>
public sealed record ListViewLayout(string Caption, IReadOnlyList<WidgetFilter> Filters);

/// <summary>Los filtros de una vista de lista.</summary>
public sealed class ViewBuilder<TEntity> where TEntity : TableEntity
{
    private readonly List<WidgetFilter> _filters = [];

    internal ViewBuilder() { }

    /// <summary>Filtro con la sintaxis de filtros sobre un campo de la tabla o de sus extensiones.</summary>
    public ViewBuilder<TEntity> Where<TValue>(Expression<Func<TEntity, TValue>> field, string filter)
    {
        _filters.Add(new WidgetFilter(ExpressionHelper.Property(field), FilterOperator.Matches, filter));
        return this;
    }

    /// <summary>Filtro sobre un campo de una extensión de tabla, desde una extensión de página.</summary>
    public ViewBuilder<TEntity> Where<TSource>(Expression<Func<TSource, object?>> field, string filter) where TSource : TableEntity
    {
        _filters.Add(new WidgetFilter(ExpressionHelper.Property(field), FilterOperator.Matches, filter));
        return this;
    }

    internal ListViewLayout ToLayout(string caption) => new(caption, [.. _filters]);
}

/// <summary>Una subpágina dentro de su anfitriona: qué página, en qué área y por qué campos se enlaza con el registro anfitrión.</summary>
public sealed record PagePartLayout(Type PartPageType, PartArea Area, IReadOnlyList<PartLink> Links, string? Caption)
{
    /// <summary>Si la subpágina se muestra para el registro anfitrión; null, siempre.</summary>
    public Func<object, bool>? VisibleWhen { get; init; }

    /// <summary>
    /// Las condiciones por nombre de método (<c>.Visible("Método")</c>, 03/12/2026): la clase que las declara (la página o
    /// la extensión de página) y el método. El compilador comprueba que existan (<c>DF0203</c>).
    /// </summary>
    public PageConditionRef? VisibleMethod { get; init; }

    /// <summary>El nombre que le dio el desarrollador (<c>.Name("…")</c>); null, el de la clase de la subpágina.</summary>
    public string? Name { get; init; }

    /// <summary>Su nombre en el árbol de la página: <see cref="Name"/> o el de la clase.</summary>
    public string ElementName => Name ?? PartPageType.Name;

    /// <summary>
    /// La subpágina de la misma página cuya fila seleccionada sigue esta (<c>.FromPart(...)</c>); null, el registro de la
    /// página. Con ella, el lado anfitrión de cada <see cref="Links"/> es un campo de la tabla de esa subpágina.
    /// </summary>
    public string? FromPart { get; init; }
}

/// <summary>
/// Un campo de la subpágina que debe ser igual a un campo del registro anfitrión:
/// filtra la subpágina y rellena los registros nuevos que se crean desde ella.
/// </summary>
public sealed record PartLink(PropertyInfo PartProperty, PropertyInfo HostProperty);

public static class ListBuilderDefaults
{
    /// <summary>Tamaño de página inicial con <see cref="PagingMode.Pages"/>.</summary>
    public const int PageSize = 50;

    /// <summary>Tamaños de página que el usuario puede elegir con <see cref="PagingMode.Pages"/>.</summary>
    public static readonly int[] PageSizes = [10, 20, 50, 100];

    /// <summary>Filas por lote con <see cref="PagingMode.InfiniteScroll"/>.</summary>
    public const int InfiniteScrollBatch = 50;
}

/// <summary>
/// Un grupo de campos de una ficha. <paramref name="Columns"/> es el número de columnas del grupo en pantallas anchas (1 o 2);
/// <paramref name="Collapsed"/> lo pliega al abrir la ficha cuando el layout es <see cref="CardLayout.FastTabs"/>.
/// </summary>
public sealed record PageGroupLayout(string Caption, IReadOnlyList<PageFieldLayout> Fields, string? Description = null, int Columns = 2, bool Collapsed = false)
{
    /// <summary>Si el grupo se muestra para la fila; null, siempre.</summary>
    public Func<object, bool>? VisibleWhen { get; init; }

    /// <summary>
    /// Las condiciones por nombre de método (<c>.Visible("Método")</c>, 03/12/2026): la clase que las declara (la página o
    /// la extensión de página) y el método. El compilador comprueba que existan (<c>DF0203</c>).
    /// </summary>
    public PageConditionRef? VisibleMethod { get; init; }
}

/// <summary>Un método de una clase de página o de extensión de página nombrado en el layout (una condición o un AssistEdit).</summary>
public sealed record PageConditionRef(Type Owner, string Method);

/// <summary>Rango de un campo numérico para los controles con límites (Stepper, Slider, Rating, Progress).</summary>
public sealed record FieldRange(double Min, double Max, double Step = 1);

/// <summary>Un campo o columna en pantalla: la propiedad de la entidad y cómo se muestra.</summary>
public sealed record PageFieldLayout(
    PropertyInfo Property,
    string? Caption,
    FieldControl Control,
    string? Format,
    int? Width,
    bool ReadOnly,
    string? Help = null,
    string? Placeholder = null,
    FieldRange? Range = null,
    string? Mask = null,
    Importance Importance = Importance.Standard,
    bool FullWidth = false,
    FieldStyle? Style = null,
    Func<object, FieldStyle>? StyleSelector = null)
{
    /// <summary>Si el campo se muestra para la fila ; null, siempre.</summary>
    public Func<object, bool>? VisibleWhen { get; init; }

    /// <summary>Si el campo se puede editar en la fila; null, según el campo. Lo comprueba también el servidor.</summary>
    public Func<object, bool>? EditableWhen { get; init; }

    /// <summary>
    /// Las condiciones por nombre de método (<c>.Visible("Método")</c>, 03/12/2026): la clase que las declara (la página o
    /// la extensión de página) y el método. El compilador comprueba que existan (<c>DF0203</c>).
    /// </summary>
    public PageConditionRef? VisibleMethod { get; init; }

    /// <summary>La condición <c>.Editable("Método")</c>, para que el compilador la compruebe.</summary>
    public PageConditionRef? EditableMethod { get; init; }

    /// <summary>
    /// El método que rellena el campo desde el botón «…» a su lado (<c>.AssistEdit("Método")</c>, 03/12/2026), o null.
    /// </summary>
    public PageConditionRef? AssistEdit { get; init; }

    /// <summary>Si es una variable de página (<see cref="PageVariableAttribute"/>) en vez de un campo de la tabla.</summary>
    public bool IsVariable => Property.DeclaringType?.IsAssignableTo(typeof(PageDefinition)) == true;

    /// <summary>
    /// Total de la columna en la barra de totales de la lista (<c>Total()</c>), calculado en SQL sobre las filas que cumplen
    /// los filtros; null, sin total.
    /// </summary>
    public TotalKind? Total { get; init; }

    /// <summary>Oculta de entrada (<c>Hidden()</c>): el usuario la puede mostrar al personalizar la página.</summary>
    public bool Hidden { get; init; }

    /// <summary>No se puede ocultar al personalizar (<c>Locked()</c>); la clave y los campos obligatorios lo están siempre.</summary>
    public bool Locked { get; init; }

    /// <summary>El nombre que le dio el desarrollador (<c>.Name("…")</c>); null, el de la propiedad.</summary>
    public string? Name { get; init; }

    /// <summary>Su nombre como ancla de las extensiones: <see cref="Name"/> o el de la propiedad.</summary>
    public string ElementName => Name ?? Property.Name;
}

/// <summary>Cómo se resume una columna en la barra de totales de una lista (<see cref="FieldBuilder.Total"/>).</summary>
public enum TotalKind
{
    /// <summary>La suma de los valores (lo normal: importes, cantidades).</summary>
    Sum,
    /// <summary>La media de los valores.</summary>
    Average,
    /// <summary>El menor valor.</summary>
    Min,
    /// <summary>El mayor valor.</summary>
    Max,
}

internal static class ExpressionHelper
{
    public static PropertyInfo Property<TEntity, TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var body = selector.Body is UnaryExpression { NodeType: ExpressionType.Convert } unary ? unary.Operand : selector.Body;
        if (body is MemberExpression { Member: PropertyInfo property } && property.DeclaringType is not null
            && property.DeclaringType.IsAssignableFrom(typeof(TEntity)))
            return property;
        throw new ArgumentException($"'{selector}' must select a property of {typeof(TEntity).Name}.", nameof(selector));
    }

    /// <summary>La propiedad de la página en <c>() =&gt; Variable</c> (una variable de página, <see cref="PageVariableAttribute"/>).</summary>
    public static PropertyInfo Variable<TValue>(Expression<Func<TValue>> selector)
    {
        var body = selector.Body is UnaryExpression { NodeType: ExpressionType.Convert } unary ? unary.Operand : selector.Body;
        if (body is MemberExpression { Member: PropertyInfo property } && property.DeclaringType?.IsAssignableTo(typeof(PageDefinition)) == true)
            return property;
        throw new ArgumentException($"'{selector}' must select a property of the page (a [PageVariable]).", nameof(selector));
    }
}

/// <summary>Un drill-down: la lista destino y los pares de campos (destino, fila) que la filtran.</summary>
public sealed record DrillDownLayout(Type Page, IReadOnlyList<DrillDownLink> Links);

/// <summary>Un par de un drill-down: el campo de la lista destino y el de la fila pulsada.</summary>
public sealed record DrillDownLink(PropertyInfo Target, PropertyInfo Row);
