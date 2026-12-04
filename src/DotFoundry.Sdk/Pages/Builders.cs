using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>Declara una columna o un campo; cada método devuelve el mismo objeto para encadenar.</summary>
public sealed class FieldBuilder
{
    internal FieldBuilder(PropertyInfo property) => Property = property;

    internal PropertyInfo Property { get; }
    internal string? CaptionKey { get; private set; }
    internal FieldControl ControlKind { get; private set; }
    internal string? FormatString { get; private set; }
    internal int? WidthPx { get; private set; }
    internal bool IsReadOnly { get; private set; }
    internal string? HelpText { get; private set; }
    internal string? PlaceholderText { get; private set; }
    internal FieldRange? RangeValue { get; private set; }
    internal string? MaskPattern { get; private set; }
    internal Importance ImportanceValue { get; private set; } = Pages.Importance.Standard;
    internal bool IsFullWidth { get; private set; }
    internal FieldStyle? FixedStyle { get; private set; }
    internal Func<object, FieldStyle>? StyleSelector { get; private set; }
    internal Func<object, bool>? VisibleWhen { get; private set; }
    internal Func<object, bool>? EditableWhen { get; private set; }
    internal PageConditionRef? VisibleMethod { get; private set; }
    internal PageConditionRef? EditableMethod { get; private set; }
    internal PageConditionRef? AssistEditMethod { get; private set; }
    internal TotalKind? TotalValue { get; private set; }
    internal bool HiddenValue { get; private set; }
    internal bool LockedValue { get; private set; }
    internal string? NameValue { get; private set; }

    /// <summary>
    /// Otro nombre para el campo (por defecto, el de su propiedad): el ancla con la que una extensión de página coloca cosas a
    /// su lado (<c>AddAfter</c>/<c>AddBefore</c>) o lo cambia (<c>Modify</c>).
    /// </summary>
    public FieldBuilder Name(string name) { NameValue = name; return this; }

    /// <summary>Caption distinto del del campo en la tabla (clave de recursos).</summary>
    public FieldBuilder Caption(string key) { CaptionKey = key; return this; }

    /// <summary>Control de Blazor Blueprint con el que se pinta, en vez del que toca por el tipo .NET.</summary>
    public FieldBuilder Control(FieldControl control) { ControlKind = control; return this; }

    /// <summary>Formato .NET para mostrar el valor, por ejemplo <c>N2</c>.</summary>
    public FieldBuilder Format(string format) { FormatString = format; return this; }

    /// <summary>Ancho de la columna en píxeles (solo en listas).</summary>
    public FieldBuilder Width(int pixels) { WidthPx = pixels; return this; }

    public FieldBuilder ReadOnly(bool readOnly = true) { IsReadOnly = readOnly; return this; }

    /// <summary>Texto de ayuda que se muestra bajo el control en la ficha.</summary>
    public FieldBuilder Help(string text) { HelpText = text; return this; }

    /// <summary>Texto que se muestra en el control mientras el campo está vacío.</summary>
    public FieldBuilder Placeholder(string text) { PlaceholderText = text; return this; }

    /// <summary>
    /// Límites de un campo numérico. Los usan <see cref="FieldControl.Stepper"/>, <see cref="FieldControl.Slider"/>,
    /// <see cref="FieldControl.Rating"/> (máximo de estrellas) y <see cref="FieldControl.Progress"/> (máximo de la barra).
    /// </summary>
    public FieldBuilder Range(double min, double max, double step = 1) { RangeValue = new FieldRange(min, max, step); return this; }

    /// <summary>Máscara de <see cref="FieldControl.Masked"/>: <c>9</c> dígito, <c>A</c> letra, <c>*</c> cualquiera; el resto, literal.</summary>
    public FieldBuilder Mask(string mask) { MaskPattern = mask; return this; }

    /// <summary>Importancia del campo en la ficha.</summary>
    public FieldBuilder Importance(Pages.Importance importance) { ImportanceValue = importance; return this; }

    /// <summary>El campo ocupa todo el ancho del grupo (los editores de texto largo lo hacen solos).</summary>
    public FieldBuilder FullWidth(bool fullWidth = true) { IsFullWidth = fullWidth; return this; }

    /// <summary>Estilo fijo con el que se pinta el valor como <see cref="FieldControl.Badge"/>.</summary>
    public FieldBuilder Style(FieldStyle style) { FixedStyle = style; StyleSelector = null; return this; }

    /// <summary>Estilo calculado a partir del registro; el valor se pinta como <see cref="FieldControl.Badge"/>.</summary>
    public FieldBuilder Style<TEntity>(Func<TEntity, FieldStyle> selector) where TEntity : TableEntity
    {
        FixedStyle = null;
        StyleSelector = entity => selector((TEntity)entity);
        return this;
    }

    /// <summary>
    /// El campo se muestra solo en las filas que cumplen la condición :
    /// <c>.Visible((Opportunity o) =&gt; o.Stage == OpportunityStage.Lost)</c>. En la ficha se reevalúa al guardar cada campo.
    /// </summary>
    public FieldBuilder Visible<TEntity>(Func<TEntity, bool> condition) where TEntity : TableEntity
    {
        VisibleWhen = entity => condition((TEntity)entity);
        return this;
    }

    /// <summary>
    /// El campo solo se edita en las filas que cumplen la condición: <c>.Editable((Invoice i) =&gt;
    /// i.Status == InvoiceStatus.Draft)</c>. Se evalúa sobre la fila guardada, también en el servidor al guardar.
    /// </summary>
    public FieldBuilder Editable<TEntity>(Func<TEntity, bool> condition) where TEntity : TableEntity
    {
        EditableWhen = entity => condition((TEntity)entity);
        return this;
    }

    /// <summary>
    /// El campo se muestra según un método de la página: <c>.Visible(nameof(ShowDetails))</c> con <c>bool ShowDetails()</c>
    /// (mira el estado de la página, <see cref="PageStateAttribute"/>) o <c>bool ShowDetails(T fila)</c>.
    /// </summary>
    public FieldBuilder Visible(string method)
    {
        VisibleWhen = PageConditions.For(method, nameof(Visible));
        VisibleMethod = new PageConditionRef(PageConditions.Building!, method);
        return this;
    }

    /// <summary>
    /// El campo se edita según un método de la página: <c>.Editable(nameof(CanEditPrices))</c> con <c>bool M()</c> o
    /// <c>bool M(T fila)</c>. Como la condición con lambda, se evalúa sobre la fila guardada y también en el servidor.
    /// </summary>
    public FieldBuilder Editable(string method)
    {
        EditableWhen = PageConditions.For(method, nameof(Editable));
        EditableMethod = new PageConditionRef(PageConditions.Building!, method);
        return this;
    }

    /// <summary>
    /// Un botón «…» junto al campo que llama a un método de la página (03/12/2026): <c>.AssistEdit(nameof(PickContact))</c>
    /// con <c>void PickContact(T fila, PageContext context)</c> o <c>Task PickContact(...)</c>. El método rellena la fila
    /// (por ejemplo, tras preguntar con <see cref="PageContext.StrMenuAsync(IReadOnlyList{string}, int, string?)"/>); lo
    /// que deje en ella queda pendiente como si lo hubiera escrito el usuario, y lo que escriba en la base de datos se
    /// confirma. No vale en un campo de solo lectura, una variable ni un campo calculado (<c>DF0201</c>).
    /// </summary>
    public FieldBuilder AssistEdit(string method)
    {
        AssistEditMethod = new PageConditionRef(PageConditions.Building ?? throw new InvalidOperationException("AssistEdit can only be used inside the Build of a page or a page extension."), method);
        return this;
    }

    /// <summary>
    /// Total de la columna en la barra bajo la lista (como los totales de las líneas de un documento): la suma, salvo
    /// que se pida otro <see cref="TotalKind"/>. Se calcula en SQL sobre todas las filas que cumplen los filtros, no solo las
    /// cargadas; con filas marcadas se añade el de la selección. Solo en columnas numéricas de una lista (<c>DF0320</c>).
    /// </summary>
    public FieldBuilder Total(TotalKind kind = TotalKind.Sum) { TotalValue = kind; return this; }

    /// <summary>
    /// Disponible pero oculta de entrada (13/11/2026): el usuario la muestra al personalizar la página.
    /// No vale en la clave ni en un campo obligatorio (DF0321).
    /// </summary>
    public FieldBuilder Hidden() { HiddenValue = true; return this; }

    /// <summary>El usuario no la puede ocultar al personalizar la página (la clave y los obligatorios ya lo están).</summary>
    public FieldBuilder Locked() { LockedValue = true; return this; }

    internal PageFieldLayout ToLayout() => new(Property, CaptionKey, ControlKind, FormatString, WidthPx, IsReadOnly || IsVariable,
        HelpText, PlaceholderText, RangeValue, MaskPattern, ImportanceValue, IsFullWidth, FixedStyle, StyleSelector)
        { VisibleWhen = VisibleWhen, EditableWhen = EditableWhen, VisibleMethod = VisibleMethod, EditableMethod = EditableMethod, AssistEdit = AssistEditMethod, Total = TotalValue, Hidden = HiddenValue, Locked = LockedValue, Name = NameValue };

    private bool IsVariable => Property.DeclaringType?.IsAssignableTo(typeof(PageDefinition)) == true;
}

internal static class PageFieldLayoutExtensions
{
    public static PageFieldLayout ToReadOnly(this PageFieldLayout layout) => layout with { ReadOnly = true };
}

/// <summary>
/// El constructor de una lista: un <see cref="PageBuilder{TEntity}"/> con la tabla principal (sus columnas, paginación, vistas
/// y filtros) ya hecha. La tabla va la primera del contenido salvo que se coloque con <c>Content(c =&gt; c.Repeater())</c>; lo
/// que se añade al contenido (grupos, subpáginas, filas, pestañas) sigue a la fila seleccionada.
/// </summary>
public class ListBuilder<TEntity> : PageBuilder<TEntity> where TEntity : TableEntity
{
    private readonly List<FieldBuilder> _columns = [];
    private readonly List<FieldBuilder> _filterFields = [];
    private readonly List<ListViewLayout> _views = [];
    private Type? _cardPage;
    private PropertyInfo? _orderBy;
    private bool _descending;
    private PagingMode _paging = PagingMode.Pages;
    private int _pageSize = ListBuilderDefaults.PageSize;
    private Func<object, bool>? _editable;
    private bool _attachments;
    private bool _changeLog;
    private bool _showCount;
    private Func<object, bool>? _refresh;
    private readonly List<WidgetFilter> _tableView = [];

    internal ListBuilder() { }

    /// <summary>
    /// La lista se vuelve a leer sola cada dos segundos mientras alguna fila mostrada cumpla la condición, para seguir un
    /// proceso en segundo plano: <c>list.RefreshWhile(p =&gt; p.Status is PackageStatus.Validating)</c>.
    /// </summary>
    public ListBuilder<TEntity> RefreshWhile(Func<TEntity, bool> condition)
    {
        _refresh = entity => condition((TEntity)entity);
        return this;
    }

    /// <summary>
    /// Las filas que muestra la lista, siempre: filtros con la sintaxis de filtros
    /// que el usuario no ve ni quita, <c>list.SourceTableView(v =&gt; v.Where(s =&gt; s.Online, "Yes"))</c>. Se suman a sus
    /// propios filtros y a los de las vistas.
    /// </summary>
    public ListBuilder<TEntity> SourceTableView(Action<ViewBuilder<TEntity>> filters)
    {
        var view = new ViewBuilder<TEntity>();
        filters(view);
        _tableView.AddRange(view.ToLayout(string.Empty).Filters);
        return this;
    }

    /// <summary>
    /// Columna con una variable de página (<see cref="PageVariableAttribute"/>) calculada por fila en
    /// <see cref="IAfterGetRecord{TEntity}"/>: <c>list.Variable(() =&gt; DaysToClose)</c>. De solo lectura; no se ordena ni se filtra.
    /// </summary>
    public FieldBuilder Variable<TValue>(Expression<Func<TValue>> variable)
    {
        var column = new FieldBuilder(ExpressionHelper.Variable(variable));
        _columns.Add(column);
        return column;
    }

    /// <summary>Qué filas se pueden cambiar en «Edit list» (el <c>Editable</c> de la página); el servidor lo comprueba al guardar.</summary>
    public ListBuilder<TEntity> Editable(Func<TEntity, bool> condition)
    {
        _editable = entity => condition((TEntity)entity);
        return this;
    }

    /// <summary>
    /// Paginación de la lista. Siempre hay una (Shiruka, 10/10/2026): con <see cref="PagingMode.Pages"/> el tamaño inicial es
    /// 10, 20, 50 o 100 y el usuario puede cambiarlo; con <see cref="PagingMode.InfiniteScroll"/> el lote es siempre de 50 y
    /// el grid se virtualiza.
    /// </summary>
    public ListBuilder<TEntity> Paging(PagingMode mode, int pageSize = ListBuilderDefaults.PageSize)
    {
        if (mode == PagingMode.Pages && !ListBuilderDefaults.PageSizes.Contains(pageSize))
            throw new ArgumentOutOfRangeException(nameof(pageSize), $"The page size must be one of {string.Join(", ", ListBuilderDefaults.PageSizes)}.");
        _paging = mode;
        _pageSize = mode == PagingMode.Pages ? pageSize : ListBuilderDefaults.InfiniteScrollBatch;
        return this;
    }

    public FieldBuilder Column<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var column = new FieldBuilder(ExpressionHelper.Property(selector));
        _columns.Add(column);
        return column;
    }

    /// <summary>Ficha que se abre al pulsar una fila y al crear un registro.</summary>
    public ListBuilder<TEntity> CardPage<TPage>() where TPage : CardPage<TEntity>
    {
        _cardPage = typeof(TPage);
        return this;
    }

    /// <summary>
    /// Ficha de otra tabla que se abre al pulsar una fila (19/10/2026): la bandeja de pasos abre el documento. <paramref name="key"/>
    /// es el campo de esta tabla con la clave de la ficha (su clave primaria de un campo o su <c>SystemId</c>). La lista no
    /// ofrece «New»: el registro nuevo sería de la otra tabla. No se combina con <see cref="CardPage{TPage}"/> (<c>DF0111</c>).
    /// </summary>
    public ListBuilder<TEntity> OpensCard<TPage>(Expression<Func<TEntity, object?>> key) where TPage : PageDefinition
    {
        _opensCard = typeof(TPage);
        _opensCardKey = ExpressionHelper.Property(key);
        return this;
    }

    private Type? _opensCard;

    /// <summary>
    /// Profundizar (03/12/2026): pulsar una fila abre la lista <typeparamref name="TPage"/> filtrada por los valores de la fila,
    /// con los pares de <see cref="DrillDownBuilder{TTarget, TEntity}.Link{TValue}"/>. Pensado para las listas de consultas
    /// (<c>ListPage&lt;FilaDeConsulta&gt;</c>): de las ventas de un cliente a sus facturas. No se combina con una ficha (<c>DF0278</c>).
    /// </summary>
    public DrillDownBuilder<TTarget, TEntity> DrillDown<TPage, TTarget>() where TPage : ListPage<TTarget> where TTarget : TableEntity
    {
        var builder = new DrillDownBuilder<TTarget, TEntity>(typeof(TPage));
        _drillDown = builder;
        return builder;
    }

    private IDrillDownBuilder? _drillDown;
    private System.Reflection.PropertyInfo? _opensCardKey;

    public ListBuilder<TEntity> OrderBy<TValue>(Expression<Func<TEntity, TValue>> selector, bool descending = false)
    {
        _orderBy = ExpressionHelper.Property(selector);
        _descending = descending;
        return this;
    }

    /// <summary>
    /// Campo que aparece en el panel de filtros de la lista sin ser columna. Todas las columnas se pueden filtrar desde el
    /// panel sin declararlas aquí.
    /// </summary>
    public FieldBuilder FilterField<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        _filterFields.Add(field);
        return field;
    }

    /// <summary>
    /// Añade una subpágina (<see cref="FactBoxPage{TEntity}"/> o <see cref="ListPartPage{TEntity}"/>) al panel lateral derecho.
    /// En una lista sigue a la fila seleccionada; se enlaza con <see cref="PartBuilder{THost}.Link{TPart}"/>.
    /// </summary>
    public PartBuilder<TEntity> FactBox<TPart>() where TPart : PageDefinition
    {
        PartBuilder<TEntity>? part = null;
        End(e => part = e.Part<TPart>());
        return part!;
    }

    /// <summary>
    /// Subpágina en el contenido, debajo de la tabla (25/11/2026): una <see cref="ListPartPage{TEntity}"/> o una
    /// <see cref="FactBoxPage{TEntity}"/> enlazada con la fila seleccionada; sin fila, pide que se seleccione una.
    /// </summary>
    public PartBuilder<TEntity> Part<TPart>() where TPart : PageDefinition
    {
        PartBuilder<TEntity>? part = null;
        Content(c => part = c.Part<TPart>());
        return part!;
    }

    /// <summary>
    /// Vista de la lista: un nombre y filtros con la sintaxis de filtros, que el
    /// usuario elige en el panel de filtros: <c>list.View("Overdue", v =&gt; v.Where(t =&gt; t.DueDate, "&lt;t").Where(t =&gt; t.State, "&lt;&gt;Closed"))</c>.
    /// </summary>
    public ListBuilder<TEntity> View(string caption, Action<ViewBuilder<TEntity>> filters)
    {
        var view = new ViewBuilder<TEntity>();
        filters(view);
        _views.Add(view.ToLayout(caption));
        return this;
    }

    /// <summary>
    /// FactBox «Attachments» con los adjuntos del registro: subir, descargar y
    /// borrar archivos. Leerlos exige poder leer la tabla; adjuntar o borrar, poder modificarla. Borrar el registro los borra.
    /// </summary>
    public ListBuilder<TEntity> Attachments() { _attachments = true; return this; }

    /// <summary>
    /// FactBox «Change log» con los últimos cambios del registro (20/11/2026): quién cambió qué campo, cuándo y de qué valor a
    /// cuál, con enlace a <i>Change Log Entries</i> filtrada por el registro. Solo se pinta a quien puede leer el registro de
    /// cambios (conjunto <c>CHANGELOG-VIEW</c>). En una tabla virtual o una extensión de tabla es el error <c>DF0280</c>.
    /// </summary>
    public ListBuilder<TEntity> ChangeLog() { _changeLog = true; return this; }

    /// <summary>
    /// La barra de totales bajo la lista muestra también cuántas filas cumplen los filtros (en una subpágina, que no tiene
    /// cabecera con el recuento). Los totales de columna se piden con <see cref="FieldBuilder.Total"/>.
    /// </summary>
    public ListBuilder<TEntity> ShowCount() { _showCount = true; return this; }

    /// <summary>
    /// Los campos en los que busca la lupa de la barra (03/12/2026), en lugar de las columnas visibles. Pueden no ser
    /// columnas. Solo campos guardados de texto, número, fecha, sí/no o enumerado (<c>DF0140</c> si no).
    /// </summary>
    public ListBuilder<TEntity> SearchIn(params Expression<Func<TEntity, object?>>[] fields)
    {
        _searchIn = [.. fields.Select(f => ExpressionHelper.Property(f))];
        return this;
    }

    /// <summary>Quita la lupa de la barra (una lista de configuración pequeña, por ejemplo). Por defecto la tiene.</summary>
    public ListBuilder<TEntity> Searchable(bool searchable = true) { _searchable = searchable; return this; }

    private System.Reflection.PropertyInfo[]? _searchIn;
    private bool _searchable = true;

    /// <summary>
    /// FactBox «Preview» que sigue a la fila seleccionada (13/11/2026): el visor del archivo de un campo <c>[Media]</c>
    /// (un PDF o una imagen; el resto ofrece descargarlo). El campo tiene que ser <c>[Media]</c> (DF0322).
    /// </summary>
    public ListBuilder<TEntity> Preview<TValue>(Expression<Func<TEntity, TValue>> mediaField)
    {
        _preview = new PreviewLayout(ExpressionHelper.Property(mediaField));
        return this;
    }

    /// <summary>FactBox «Preview» con el primer adjunto de la fila seleccionada (<see cref="Attachments"/>).</summary>
    public ListBuilder<TEntity> Preview()
    {
        _preview = new PreviewLayout(null);
        return this;
    }

    private PreviewLayout? _preview;

    internal virtual PageLayout ToLayout()
    {
        // La tabla principal va la primera si no se colocó en otro sitio.
        var content = ContentElements.ToElements();
        if (!PageLayoutTree.Flatten(content).OfType<RepeaterElement>().Any())
            content = [new RepeaterElement(PageZones.Repeater), .. content];
        return WithElements(Layout(), content);
    }

    private PageLayout Layout() => new(_columns.Select(c => c.ToLayout()).ToList(), [], _cardPage, _orderBy, _descending, _paging, _pageSize,
        [], _filterFields.Select(f => f.ToLayout()).ToList()) { Views = [.. _views], EditableWhen = _editable, Attachments = _attachments, ChangeLog = _changeLog, ShowCount = _showCount, SearchIn = _searchIn, Searchable = _searchable, Preview = _preview, TableView = [.. _tableView], RefreshWhen = _refresh, OpensCard = _opensCard, OpensCardKey = _opensCardKey, DrillDown = _drillDown?.ToLayout() };
}

/// <summary>
/// El constructor de una ficha: un <see cref="PageBuilder{TEntity}"/> con los grupos y el layout de ficha ya hechos. Grupos,
/// subpáginas, filas y pestañas se pintan en el orden en que se declaran; los grupos seguidos usan el <see cref="Layout"/>.
/// </summary>
public sealed class CardBuilder<TEntity> : PageBuilder<TEntity> where TEntity : TableEntity
{
    private CardLayout _layout = CardLayout.Cards;
    private Func<object, bool>? _editable;
    private string? _readOnlyMessage;
    private bool _attachments;
    private bool _changeLog;
    private Func<object, bool>? _refresh;

    internal CardBuilder() { }

    /// <summary>
    /// La ficha se vuelve a leer sola cada dos segundos mientras su fila cumpla la condición y no haya cambios sin guardar:
    /// <c>card.RefreshWhile(e =&gt; e.State is EnvironmentState.Creating)</c>.
    /// </summary>
    public CardBuilder<TEntity> RefreshWhile(Func<TEntity, bool> condition)
    {
        _refresh = entity => condition((TEntity)entity);
        return this;
    }

    /// <summary>
    /// La ficha solo se edita si la fila cumple la condición; si no, todos los campos
    /// son de solo lectura y arriba se muestra <paramref name="message"/>. El servidor rechaza el cambio al guardar.
    /// </summary>
    public CardBuilder<TEntity> Editable(Func<TEntity, bool> condition, string? message = null)
    {
        _editable = entity => condition((TEntity)entity);
        _readOnlyMessage = message;
        return this;
    }

    /// <summary>Cómo se colocan los grupos: tarjetas apiladas (por defecto), FastTabs plegables o pestañas.</summary>
    public CardBuilder<TEntity> Layout(CardLayout layout) { _layout = layout; return this; }

    /// <summary>
    /// Subpágina en el contenido, en el orden en que se declara (las líneas de un documento): una
    /// <see cref="ListPartPage{TEntity}"/> o una <see cref="FactBoxPage{TEntity}"/> enlazada con el registro de la ficha.
    /// </summary>
    public PartBuilder<TEntity> Part<TPart>() where TPart : PageDefinition
    {
        PartBuilder<TEntity>? part = null;
        Content(c => part = c.Part<TPart>());
        return part!;
    }

    /// <summary>Subpágina (<see cref="FactBoxPage{TEntity}"/> o <see cref="ListPartPage{TEntity}"/>) en el panel lateral derecho, plegable.</summary>
    public PartBuilder<TEntity> FactBox<TPart>() where TPart : PageDefinition
    {
        PartBuilder<TEntity>? part = null;
        End(e => part = e.Part<TPart>());
        return part!;
    }

    /// <summary>Grupo de campos (una sección del formulario), detrás de lo ya declarado en el contenido.</summary>
    public CardBuilder<TEntity> Group(string caption, Action<GroupBuilder<TEntity>> fields)
    {
        Content(c => c.Group(caption, fields));
        return this;
    }

    /// <summary>
    /// FactBox «Attachments» con los adjuntos del registro: subir, descargar y
    /// borrar archivos. Leerlos exige poder leer la tabla; adjuntar o borrar, poder modificarla. Borrar el registro los borra.
    /// </summary>
    public CardBuilder<TEntity> Attachments() { _attachments = true; return this; }

    /// <summary>
    /// FactBox «Change log» con los últimos cambios del registro (20/11/2026): quién cambió qué campo, cuándo y de qué valor a
    /// cuál, con enlace a <i>Change Log Entries</i> filtrada por el registro. Solo se pinta a quien puede leer el registro de
    /// cambios (conjunto <c>CHANGELOG-VIEW</c>). En una tabla virtual o una extensión de tabla es el error <c>DF0280</c>.
    /// </summary>
    public CardBuilder<TEntity> ChangeLog() { _changeLog = true; return this; }

    internal PageLayout ToLayout() => WithElements(new PageLayout([], [], null, null, false, Layout: _layout)
        { EditableWhen = _editable, ReadOnlyMessage = _readOnlyMessage, Attachments = _attachments, ChangeLog = _changeLog, RefreshWhen = _refresh },
        ContentElements.ToElements());
}

public sealed class GroupBuilder<TEntity> : IElementSource where TEntity : TableEntity
{
    private readonly List<FieldBuilder> _fields = [];
    private readonly string _caption;
    private string? _description;
    private int _columns = 2;
    private bool _collapsed;
    private Func<object, bool>? _visible;
    private string? _name;
    private int _span = 12;

    internal GroupBuilder(string caption) => _caption = caption;

    /// <summary>Otro nombre para el grupo (por defecto, su caption): el ancla de las extensiones y la clave de la personalización.</summary>
    public GroupBuilder<TEntity> Name(string name) { _name = name; return this; }

    /// <summary>Columnas que ocupa dentro de una fila (<c>c.Row(...)</c>), de 1 a 12.</summary>
    public GroupBuilder<TEntity> Span(int columns) { _span = columns; return this; }

    /// <summary>Un campo de una extensión de tabla (<c>g.Field&lt;CustomerFleet&gt;(f =&gt; f.FleetManager)</c>).</summary>
    public FieldBuilder Field<TSource>(Expression<Func<TSource, object?>> selector) where TSource : TableEntity
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        _fields.Add(field);
        return field;
    }

    PageElement IElementSource.ToElement() => new GroupElement(_name ?? _caption, ToLayout(_caption)) { Span = _span, ExplicitName = _name is not null };

    /// <summary>Campo con una variable de página (<see cref="PageVariableAttribute"/>), de solo lectura: <c>g.Variable(() =&gt; DaysToClose)</c>.</summary>
    public FieldBuilder Variable<TValue>(Expression<Func<TValue>> variable)
    {
        var field = new FieldBuilder(ExpressionHelper.Variable(variable));
        _fields.Add(field);
        return field;
    }

    /// <summary>El grupo se muestra solo si la fila cumple la condición.</summary>
    public GroupBuilder<TEntity> Visible(Func<TEntity, bool> condition)
    {
        _visible = entity => condition((TEntity)entity);
        return this;
    }

    /// <summary>El grupo se muestra según un método de la página (<c>bool M()</c> o <c>bool M(T fila)</c>).</summary>
    public GroupBuilder<TEntity> Visible(string method)
    {
        _visible = PageConditions.For(method, nameof(Visible));
        _visibleMethod = new PageConditionRef(PageConditions.Building!, method);
        return this;
    }

    private PageConditionRef? _visibleMethod;

    public FieldBuilder Field<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        _fields.Add(field);
        return field;
    }

    /// <summary>Texto que se muestra bajo el título del grupo.</summary>
    public GroupBuilder<TEntity> Description(string text) { _description = text; return this; }

    /// <summary>Columnas del grupo en pantallas anchas: 1 o 2 (por defecto 2).</summary>
    public GroupBuilder<TEntity> Columns(int columns)
    {
        if (columns is < 1 or > 2) throw new ArgumentOutOfRangeException(nameof(columns), "A group has 1 or 2 columns.");
        _columns = columns;
        return this;
    }

    /// <summary>El grupo se abre plegado cuando la ficha usa <see cref="CardLayout.FastTabs"/>.</summary>
    public GroupBuilder<TEntity> Collapsed(bool collapsed = true) { _collapsed = collapsed; return this; }

    internal PageGroupLayout ToLayout(string caption) => new(caption, _fields.Select(f => f.ToLayout()).ToList(), _description, _columns, _collapsed) { VisibleWhen = _visible, VisibleMethod = _visibleMethod };
}

/// <summary>Campos de un FactBox: una lista plana de solo lectura, sin grupos.</summary>
public sealed class FactBoxBuilder<TEntity> where TEntity : TableEntity
{
    private readonly List<FieldBuilder> _fields = [];

    internal FactBoxBuilder() { }

    /// <summary>Una variable de página (<see cref="PageVariableAttribute"/>) calculada para el registro del FactBox.</summary>
    public FieldBuilder Variable<TValue>(Expression<Func<TValue>> variable)
    {
        var field = new FieldBuilder(ExpressionHelper.Variable(variable));
        _fields.Add(field);
        return field;
    }

    public FieldBuilder Field<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        _fields.Add(field);
        return field;
    }

    internal PageLayout ToLayout() => new([], [new PageGroupLayout(string.Empty, _fields.Select(f => f.ToLayout().ToReadOnly()).ToList())], null, null, false);
}

/// <summary>Una subpágina colocada en una página anfitriona de entidad <typeparamref name="THost"/>: su título y los campos que la enlazan.</summary>
public sealed class PartBuilder<THost> : IElementSource where THost : TableEntity
{
    private readonly Type _partPage;
    private readonly PartArea _area;
    private readonly List<PartLink> _links = [];
    private string? _caption;
    private Func<object, bool>? _visible;
    private string? _name;
    private string? _fromPart;
    private int _span = 12;

    internal PartBuilder(Type partPage, PartArea area)
    {
        _partPage = partPage;
        _area = area;
    }

    /// <summary>Título con el que se muestra la subpágina; por defecto, el caption de la página.</summary>
    public PartBuilder<THost> Caption(string caption) { _caption = caption; return this; }

    /// <summary>La subpágina se muestra solo si el registro anfitrión cumple la condición.</summary>
    public PartBuilder<THost> Visible(Func<THost, bool> condition)
    {
        _visible = entity => condition((THost)entity);
        return this;
    }

    /// <summary>La subpágina se muestra según un método de la página anfitriona (<c>bool M()</c> o <c>bool M(THost fila)</c>).</summary>
    public PartBuilder<THost> Visible(string method)
    {
        _visible = PageConditions.For(method, nameof(Visible));
        _visibleMethod = new PageConditionRef(PageConditions.Building!, method);
        return this;
    }

    private PageConditionRef? _visibleMethod;

    /// <summary>
    /// Un campo de la entidad de la subpágina que debe coincidir con un campo del registro anfitrión:
    /// la subpágina se filtra por él y los registros nuevos creados desde ella lo heredan. Se puede llamar varias veces.
    /// </summary>
    public PartBuilder<THost> Link<TPart>(Expression<Func<TPart, object?>> partField, Expression<Func<THost, object?>> hostField) where TPart : TableEntity
    {
        _links.Add(new PartLink(ExpressionHelper.Property(partField), ExpressionHelper.Property(hostField)));
        return this;
    }

    /// <summary>Otro nombre (por defecto, el de la clase de la subpágina): el ancla de las extensiones.</summary>
    public PartBuilder<THost> Name(string name) { _name = name; return this; }

    /// <summary>Columnas que ocupa dentro de una fila (<c>c.Row(...)</c>), de 1 a 12.</summary>
    public PartBuilder<THost> Span(int columns) { _span = columns; return this; }

    /// <summary>
    /// La subpágina sigue a la fila seleccionada de otra subpágina de la misma página (un ListPart, por su nombre) en vez de
    /// al registro de la página: el FactBox del artículo de la línea elegida. Los enlaces se escriben entonces contra la
    /// tabla de esa subpágina, con <see cref="Link{TPart, TSource}"/>.
    /// </summary>
    public PartBuilder<THost> FromPart(string part) { _fromPart = part; return this; }

    /// <summary>La subpágina sigue a la fila seleccionada de la subpágina <typeparamref name="TSourcePart"/> (por su nombre de clase).</summary>
    public PartBuilder<THost> FromPart<TSourcePart>() where TSourcePart : PageDefinition => FromPart(typeof(TSourcePart).Name);

    /// <summary>
    /// Un enlace contra la fila de otra subpágina (<see cref="FromPart"/>): el campo de esta subpágina y el de la tabla de
    /// aquella, <c>.FromPart&lt;SalesLinesPart&gt;().Link&lt;Item, SalesLine&gt;(i =&gt; i.No, l =&gt; l.ItemNo)</c>.
    /// </summary>
    public PartBuilder<THost> Link<TPart, TSource>(Expression<Func<TPart, object?>> partField, Expression<Func<TSource, object?>> sourceField)
        where TPart : TableEntity where TSource : TableEntity
    {
        _links.Add(new PartLink(ExpressionHelper.Property(partField), ExpressionHelper.Property(sourceField)));
        return this;
    }

    PageElement IElementSource.ToElement()
    {
        var layout = ToLayout();
        return new PartElement(layout.ElementName, layout) { Span = _span, ExplicitName = _name is not null };
    }

    internal PagePartLayout ToLayout() => new(_partPage, _area, _links, _caption) { VisibleWhen = _visible, VisibleMethod = _visibleMethod, Name = _name, FromPart = _fromPart };
}

internal interface IDrillDownBuilder
{
    DrillDownLayout ToLayout();
}

/// <summary>Los pares de campos de un drill-down: el de la lista destino y el de la fila pulsada.</summary>
public sealed class DrillDownBuilder<TTarget, TEntity> : IDrillDownBuilder where TTarget : TableEntity where TEntity : TableEntity
{
    private readonly Type _page;
    private readonly List<DrillDownLink> _links = [];

    internal DrillDownBuilder(Type page) => _page = page;

    /// <summary>La lista destino se filtra por <paramref name="target"/> igual al valor de <paramref name="row"/> en la fila pulsada.</summary>
    public DrillDownBuilder<TTarget, TEntity> Link<TValue>(Expression<Func<TTarget, TValue>> target, Expression<Func<TEntity, TValue>> row)
    {
        _links.Add(new DrillDownLink(ExpressionHelper.Property(target), ExpressionHelper.Property(row)));
        return this;
    }

    DrillDownLayout IDrillDownBuilder.ToLayout() => new(_page, [.. _links]);
}
