using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>Cómo se colocan los nodos que todavía no tienen una posición guardada.</summary>
public enum DiagramArrangement
{
    /// <summary>En capas de izquierda a derecha siguiendo los enlaces (los nodos sin enlaces de entrada a la izquierda); sin enlaces, en rejilla.</summary>
    Layered,
    /// <summary>En rejilla, por el orden de la tabla.</summary>
    Grid,
}

/// <summary>Sentido en el que avanzan las capas del diagrama (y las flechas, en un diagrama en capas).</summary>
public enum DiagramDirection
{
    /// <summary>Las capas de izquierda a derecha.</summary>
    LeftToRight,
    /// <summary>Las capas de arriba abajo (un organigrama).</summary>
    TopToBottom,
}

/// <summary>Anchura del nodo.</summary>
public enum DiagramNodeSize
{
    /// <summary>Estrecho (12 rem): solo título y una o dos líneas.</summary>
    Compact,
    /// <summary>Normal (16 rem).</summary>
    Medium,
    /// <summary>Ancho (20 rem): para varios campos o textos largos.</summary>
    Wide,
}

/// <summary>Forma del nodo (siempre un Item de Blueprint; cambia el borde y el fondo).</summary>
public enum DiagramNodeShape
{
    /// <summary>Tarjeta con borde y sombra.</summary>
    Card,
    /// <summary>Tarjeta con las esquinas muy redondeadas.</summary>
    Rounded,
    /// <summary>Sin borde, sobre fondo atenuado.</summary>
    Plain,
}

/// <summary>Trazado de las flechas.</summary>
public enum DiagramLine
{
    /// <summary>Tramos horizontales y verticales en ángulo recto.</summary>
    Orthogonal,
    /// <summary>Recta entre los dos nodos.</summary>
    Straight,
    /// <summary>Curva suave.</summary>
    Curved,
}

/// <summary>Puntas de las flechas.</summary>
public enum DiagramArrows
{
    /// <summary>Sin punta (una relación simétrica).</summary>
    None,
    /// <summary>Punta en el destino.</summary>
    Forward,
    /// <summary>Punta en los dos extremos.</summary>
    Both,
}

/// <summary>Zoom con el que se abre el diagrama.</summary>
public enum DiagramZoom
{
    /// <summary>Encuadra todos los nodos sin ampliar por encima del tamaño natural.</summary>
    Fit,
    /// <summary>Tamaño natural (100 %), con el conjunto centrado.</summary>
    Natural,
}

/// <summary>
/// Página de diagrama (Shiruka, 10/10/2026): las filas de una tabla como nodos que se arrastran, con los enlaces leídos de
/// una tabla de enlaces o de un campo «padre» de la propia tabla. Se pinta con Z.Blazor.Diagrams. Las posiciones de los
/// nodos se guardan por empresa en <c>dotfoundry.diagram_layout</c>; doble clic en un nodo abre su ficha. Si se declara una
/// tabla de enlaces y <see cref="DiagramBuilder{TNode}.Editable(bool)"/>, el usuario crea enlaces arrastrando desde un nodo y los
/// borra con Suprimir (con los permisos de insertar y borrar en esa tabla).
/// </summary>
public abstract class DiagramPage<TNode> : PageDefinition where TNode : TableEntity
{
    public override PageKind Kind => PageKind.Diagram;
    public override Type EntityType => typeof(TNode);

    protected abstract void Build(DiagramBuilder<TNode> diagram);

    public override PageLayout BuildLayout()
    {
        var builder = new DiagramBuilder<TNode>();
        Build(builder);
        return builder.ToLayout();
    }
}

public static class DiagramDefaults
{
    /// <summary>Nodos que se cargan como máximo si la página no dice otra cosa (un diagrama no se pagina).</summary>
    public const int MaxNodes = 200;

    /// <summary>Tope absoluto de nodos de un diagrama.</summary>
    public const int MaxNodesLimit = 1000;

    /// <summary>Separación entre nodos de una misma capa (o fila de la rejilla), en píxeles sin zoom.</summary>
    public const double NodeGap = 56;

    /// <summary>Separación entre capas (o columnas de la rejilla), en píxeles sin zoom.</summary>
    public const double LayerGap = 160;

    /// <summary>Margen alrededor del conjunto al encuadrar, en píxeles.</summary>
    public const double Margin = 64;

    public const double MinZoom = 0.2;
    public const double MaxZoom = 2;
}

/// <summary>Declara un diagrama: qué muestra cada nodo y con qué forma, de dónde salen los enlaces y cómo se pintan, cómo se colocan los nodos y qué puede hacer el usuario.</summary>
public sealed class DiagramBuilder<TNode> where TNode : TableEntity
{
    private readonly List<FieldBuilder> _fields = [];
    private readonly List<WidgetFilter> _filters = [];
    private readonly List<PartBuilder<TNode>> _parts = [];
    private PropertyInfo? _title;
    private PropertyInfo? _key;
    private PropertyInfo? _parent;
    private DiagramLinkBuilder? _links;
    private string? _icon;
    private Type? _cardPage;
    private PropertyInfo? _orderBy;
    private bool _descending;
    private DiagramArrangement _arrangement = DiagramArrangement.Layered;
    private int _maxNodes = DiagramDefaults.MaxNodes;
    private bool _createLinks;
    private bool _deleteLinks;
    private readonly List<FieldBuilder> _badges = [];
    private PropertyInfo? _subtitle;
    private PropertyInfo? _accent;
    private DiagramNodeSize _nodeSize = DiagramNodeSize.Medium;
    private DiagramNodeShape _nodeShape = DiagramNodeShape.Card;
    private DiagramDirection _direction = DiagramDirection.LeftToRight;
    private double _nodeGap = DiagramDefaults.NodeGap;
    private double _layerGap = DiagramDefaults.LayerGap;
    private double _margin = DiagramDefaults.Margin;
    private DiagramZoom _zoom = DiagramZoom.Fit;
    private double _minZoom = DiagramDefaults.MinZoom;
    private double _maxZoom = DiagramDefaults.MaxZoom;
    private bool _zoomable = true;
    private bool _movable = true;
    private bool _multiSelect = true;

    internal DiagramBuilder() { }

    /// <summary>Campo que da título al nodo (el nombre). Obligatorio.</summary>
    public DiagramBuilder<TNode> Title<TValue>(Expression<Func<TNode, TValue>> selector)
    {
        _title = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>
    /// Campo que identifica el nodo para los enlaces (lo que guardan los campos origen y destino de la tabla de enlaces, o el
    /// campo padre). Por defecto, la clave primaria de la tabla si tiene un solo campo.
    /// </summary>
    public DiagramBuilder<TNode> Key<TValue>(Expression<Func<TNode, TValue>> selector)
    {
        _key = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>Un campo más que se muestra dentro del nodo, bajo el título, con el control que toque (<c>Control(FieldControl.Badge)</c>…).</summary>
    public FieldBuilder Field<TValue>(Expression<Func<TNode, TValue>> selector)
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        _fields.Add(field);
        return field;
    }

    /// <summary>Icono de Lucide (<c>building-2</c>, <c>user</c>…) que acompaña al título de cada nodo.</summary>
    public DiagramBuilder<TNode> Icon(string name) { _icon = name; return this; }

    /// <summary>Campo que se escribe en pequeño bajo el título (un código, una categoría).</summary>
    public DiagramBuilder<TNode> Subtitle<TValue>(Expression<Func<TNode, TValue>> selector)
    {
        _subtitle = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>
    /// Campo que se pinta como insignia en la cabecera del nodo, a la derecha del título (un estado). Un enumerado con
    /// <see cref="StyleAttribute"/> en sus miembros da a cada valor su color.
    /// </summary>
    public FieldBuilder Badge<TValue>(Expression<Func<TNode, TValue>> selector)
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        field.Control(FieldControl.Badge);
        _badges.Add(field);
        return field;
    }

    /// <summary>
    /// Campo que da color al nodo (una franja en el borde y el icono): el <see cref="FieldStyle"/> del valor, por el
    /// <see cref="StyleAttribute"/> del miembro del enumerado o, en un booleano, favorable si es cierto. Los colores son los
    /// del tema (principal, éxito, aviso, peligro, información), así siguen al modo claro y oscuro.
    /// </summary>
    public DiagramBuilder<TNode> Accent<TValue>(Expression<Func<TNode, TValue>> selector)
    {
        _accent = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>Anchura del nodo (normal por defecto).</summary>
    public DiagramBuilder<TNode> NodeSize(DiagramNodeSize size) { _nodeSize = size; return this; }

    /// <summary>Forma del nodo (tarjeta por defecto).</summary>
    public DiagramBuilder<TNode> NodeShape(DiagramNodeShape shape) { _nodeShape = shape; return this; }

    /// <summary>Sentido de las capas: de izquierda a derecha (por defecto) o de arriba abajo.</summary>
    public DiagramBuilder<TNode> Direction(DiagramDirection direction) { _direction = direction; return this; }

    /// <summary>
    /// Separación al colocar los nodos, en píxeles sin zoom: entre los nodos de una capa (<paramref name="betweenNodes"/>, 56
    /// por defecto) y entre capas (<paramref name="betweenLayers"/>, 160 por defecto). En rejilla, entre filas y columnas.
    /// </summary>
    public DiagramBuilder<TNode> Spacing(double betweenNodes, double betweenLayers)
    {
        _nodeGap = Math.Clamp(betweenNodes, 0, 1000);
        _layerGap = Math.Clamp(betweenLayers, 0, 1000);
        return this;
    }

    /// <summary>Margen alrededor del conjunto al encuadrar (64 píxeles por defecto).</summary>
    public DiagramBuilder<TNode> Margin(double pixels) { _margin = Math.Clamp(pixels, 0, 500); return this; }

    /// <summary>Zoom con el que se abre (encuadrar por defecto) y, opcionalmente, el mínimo y el máximo que admite la rueda (0,2 y 2).</summary>
    public DiagramBuilder<TNode> Zoom(DiagramZoom initial, double? min = null, double? max = null)
    {
        _zoom = initial;
        if (min is { } lower) _minZoom = Math.Clamp(lower, 0.05, 1);
        if (max is { } upper) _maxZoom = Math.Clamp(upper, 1, 10);
        return this;
    }

    /// <summary>Con <c>false</c>, el zoom queda fijo (ni rueda ni encuadre).</summary>
    public DiagramBuilder<TNode> Zoomable(bool zoomable = true) { _zoomable = zoomable; return this; }

    /// <summary>Con <c>false</c>, los nodos no se arrastran (ni se guardan posiciones ni hay «Arrange»): un diagrama solo de lectura.</summary>
    public DiagramBuilder<TNode> Movable(bool movable = true) { _movable = movable; return this; }

    /// <summary>Con <c>false</c>, solo se selecciona un nodo a la vez (sin Shift ni caja de selección).</summary>
    public DiagramBuilder<TNode> MultiSelect(bool multiSelect = true) { _multiSelect = multiSelect; return this; }

    /// <summary>Ficha que se abre al hacer doble clic en un nodo; por defecto, la primera ficha de la tabla.</summary>
    public DiagramBuilder<TNode> CardPage<TPage>() where TPage : CardPage<TNode>
    {
        _cardPage = typeof(TPage);
        return this;
    }

    /// <summary>
    /// Enlaces desde una tabla aparte: cada fila es una flecha del nodo cuyo <see cref="Key{TValue}"/> vale <paramref name="from"/>
    /// al que vale <paramref name="to"/> (un organigrama con una tabla de dependencias, una red de clientes). Los dos campos deben
    /// tener el tipo del campo clave del nodo.
    /// </summary>
    public DiagramLinkBuilder Links<TLink>(Expression<Func<TLink, object?>> from, Expression<Func<TLink, object?>> to) where TLink : TableEntity
    {
        _links = new DiagramLinkBuilder(typeof(TLink), ExpressionHelper.Property(from), ExpressionHelper.Property(to));
        _parent = null;
        return _links;
    }

    /// <summary>
    /// Enlaces desde un campo de la propia tabla que apunta al nodo padre (una jerarquía de clientes): una flecha del padre a
    /// cada hijo. El campo debe tener el tipo del campo clave del nodo (anulable para las raíces).
    /// </summary>
    public DiagramBuilder<TNode> Parent<TValue>(Expression<Func<TNode, TValue>> selector)
    {
        _parent = ExpressionHelper.Property(selector);
        _links = null;
        return this;
    }

    /// <summary>Filtro fijo sobre los nodos (solo los clientes activos), con los mismos operadores que los widgets.</summary>
    public DiagramBuilder<TNode> Where<TValue>(Expression<Func<TNode, TValue>> field, FilterOperator op, object? value = null, object? valueEnd = null)
    {
        _filters.Add(new WidgetFilter(ExpressionHelper.Property(field), op, value, valueEnd));
        return this;
    }

    /// <summary>Filtro fijo sobre los nodos con la sintaxis de filtros (<c>"&lt;&gt;Closed"</c>, <c>"-CY..t"</c>).</summary>
    public DiagramBuilder<TNode> Where<TValue>(Expression<Func<TNode, TValue>> field, string filter)
        => Where(field, FilterOperator.Matches, filter);

    /// <summary>Orden en que se leen (y se colocan) los nodos; por defecto, el de la clave primaria.</summary>
    public DiagramBuilder<TNode> OrderBy<TValue>(Expression<Func<TNode, TValue>> selector, bool descending = false)
    {
        _orderBy = ExpressionHelper.Property(selector);
        _descending = descending;
        return this;
    }

    /// <summary>Cómo se colocan los nodos sin posición guardada (por defecto en capas siguiendo los enlaces).</summary>
    public DiagramBuilder<TNode> Arrangement(DiagramArrangement arrangement) { _arrangement = arrangement; return this; }

    /// <summary>Cuántos nodos se cargan como máximo (de 1 a 1000; 200 por defecto). Un diagrama no se pagina.</summary>
    public DiagramBuilder<TNode> MaxNodes(int count)
    {
        _maxNodes = Math.Clamp(count, 1, DiagramDefaults.MaxNodesLimit);
        return this;
    }

    /// <summary>
    /// El usuario puede crear enlaces arrastrando desde un nodo a otro y borrar el enlace seleccionado con Suprimir. Solo con
    /// una tabla de enlaces (<see cref="Links{TLink}"/>); cada cambio inserta o borra una fila con los permisos de esa tabla.
    /// </summary>
    public DiagramBuilder<TNode> Editable(bool editable = true) => Editable(editable, editable);

    /// <summary>Por separado: crear enlaces arrastrando (<paramref name="create"/>) y borrar el seleccionado (<paramref name="delete"/>).</summary>
    public DiagramBuilder<TNode> Editable(bool create, bool delete)
    {
        _createLinks = create;
        _deleteLinks = delete;
        return this;
    }

    /// <summary>FactBox en el panel lateral derecho, que sigue al nodo seleccionado.</summary>
    public PartBuilder<TNode> FactBox<TPart>() where TPart : PageDefinition
    {
        var part = new PartBuilder<TNode>(typeof(TPart), PartArea.FactBox);
        _parts.Add(part);
        return part;
    }

    internal PageLayout ToLayout()
    {
        if (_title is null)
            throw new InvalidOperationException("A diagram page needs Title(...): the field that names each node.");
        var node = new DiagramNodeLayout(_nodeSize, _nodeShape, _subtitle, _badges.Select(b => b.ToLayout().ToReadOnly()).ToList(), _accent);
        var canvas = new DiagramCanvasLayout(_direction, _nodeGap, _layerGap, _margin, _zoom, _minZoom, _maxZoom, _zoomable, _movable, _multiSelect);
        var diagram = new DiagramLayout(_title, _key, _fields.Select(f => f.ToLayout().ToReadOnly()).ToList(), _icon, _links?.ToLayout(), _parent,
            _filters, _arrangement, _maxNodes, _createLinks && _links is not null, _deleteLinks && _links is not null, node, canvas);
        return new PageLayout([], [], _cardPage, _orderBy, _descending, Parts: _parts.Select(p => p.ToLayout()).ToList(), Diagram: diagram);
    }
}

/// <summary>Cómo se muestra cada enlace de una tabla de enlaces y qué ficha abre.</summary>
public sealed class DiagramLinkBuilder
{
    private readonly Type _linkTable;
    private readonly PropertyInfo _from;
    private readonly PropertyInfo _to;
    private PropertyInfo? _label;
    private Type? _cardPage;
    private PropertyInfo? _style;
    private DiagramArrows _arrows = DiagramArrows.Forward;
    private DiagramLine _line = DiagramLine.Orthogonal;
    private int _width = 2;
    private bool _labels = true;

    internal DiagramLinkBuilder(Type linkTable, PropertyInfo from, PropertyInfo to)
    {
        _linkTable = linkTable;
        _from = from;
        _to = to;
    }

    /// <summary>Campo de la fila de enlace que se escribe sobre la flecha (un tipo de relación).</summary>
    public DiagramLinkBuilder Label<TLink, TValue>(Expression<Func<TLink, TValue>> selector) where TLink : TableEntity
    {
        var property = ExpressionHelper.Property(selector);
        if (!property.DeclaringType!.IsAssignableFrom(_linkTable))
            throw new ArgumentException($"'{property.Name}' is not a property of {_linkTable.Name}.", nameof(selector));
        _label = property;
        return this;
    }

    /// <summary>Ficha de la fila de enlace, que se abre con doble clic sobre la flecha.</summary>
    public DiagramLinkBuilder CardPage<TPage>() where TPage : PageDefinition
    {
        _cardPage = typeof(TPage);
        return this;
    }

    /// <summary>Con <c>false</c>, la flecha no lleva punta (una relación simétrica); lo mismo que <see cref="Arrows"/> con <see cref="DiagramArrows.None"/>.</summary>
    public DiagramLinkBuilder Directed(bool directed = true) => Arrows(directed ? DiagramArrows.Forward : DiagramArrows.None);

    /// <summary>Puntas de la flecha: en el destino (por defecto), en los dos extremos o ninguna.</summary>
    public DiagramLinkBuilder Arrows(DiagramArrows arrows) { _arrows = arrows; return this; }

    /// <summary>Trazado: en ángulo recto (por defecto), recto o curvo.</summary>
    public DiagramLinkBuilder Line(DiagramLine line) { _line = line; return this; }

    /// <summary>Grosor del trazo en píxeles (de 1 a 6; 2 por defecto).</summary>
    public DiagramLinkBuilder Width(int pixels) { _width = Math.Clamp(pixels, 1, 6); return this; }

    /// <summary>Con <c>false</c>, no se escribe la etiqueta aunque haya <see cref="Label{TLink,TValue}"/> (queda para el tooltip y la ficha).</summary>
    public DiagramLinkBuilder Labels(bool show = true) { _labels = show; return this; }

    /// <summary>
    /// Campo de la fila de enlace que da color a la flecha: el <see cref="FieldStyle"/> de su valor (por el <see cref="StyleAttribute"/>
    /// del miembro del enumerado, o favorable en un booleano cierto), con los colores del tema. Suele ser el mismo campo que la etiqueta.
    /// </summary>
    public DiagramLinkBuilder Style<TLink, TValue>(Expression<Func<TLink, TValue>> selector) where TLink : TableEntity
    {
        var property = ExpressionHelper.Property(selector);
        if (!property.DeclaringType!.IsAssignableFrom(_linkTable))
            throw new ArgumentException($"'{property.Name}' is not a property of {_linkTable.Name}.", nameof(selector));
        _style = property;
        return this;
    }

    internal DiagramLinkLayout ToLayout() => new(_linkTable, _from, _to, _label, _cardPage, _arrows != DiagramArrows.None, _arrows, _line, _width, _labels, _style);
}

/// <summary>Resultado inmutable de <c>Build</c> de un diagrama: lo que el runtime lee y el motor de UI pinta.</summary>
public sealed record DiagramLayout(
    PropertyInfo Title,
    PropertyInfo? Key,
    IReadOnlyList<PageFieldLayout> Fields,
    string? Icon,
    DiagramLinkLayout? Links,
    PropertyInfo? Parent,
    IReadOnlyList<WidgetFilter> Filters,
    DiagramArrangement Arrangement,
    int MaxNodes,
    bool Editable,
    bool DeletableLinks,
    DiagramNodeLayout Node,
    DiagramCanvasLayout Canvas)
{
    /// <summary>Si el usuario puede crear o borrar enlaces desde el lienzo (alguna de las dos cosas).</summary>
    public bool EditableLinks => Editable || DeletableLinks;
}

/// <summary>Cómo se pinta cada nodo: tamaño, forma, subtítulo, insignias de cabecera y campo que le da color.</summary>
public sealed record DiagramNodeLayout(DiagramNodeSize Size, DiagramNodeShape Shape, PropertyInfo? Subtitle, IReadOnlyList<PageFieldLayout> Badges, PropertyInfo? Accent);

/// <summary>El lienzo: sentido y separación de la colocación, margen y zoom, y qué puede hacer el usuario.</summary>
public sealed record DiagramCanvasLayout(
    DiagramDirection Direction,
    double NodeGap,
    double LayerGap,
    double Margin,
    DiagramZoom Zoom,
    double MinZoom,
    double MaxZoom,
    bool Zoomable,
    bool Movable,
    bool MultiSelect);

/// <summary>Los enlaces de un diagrama leídos de una tabla aparte: origen, destino, etiqueta, ficha y aspecto de la flecha.</summary>
public sealed record DiagramLinkLayout(
    Type LinkTable,
    PropertyInfo From,
    PropertyInfo To,
    PropertyInfo? Label,
    Type? CardPageType,
    bool Directed,
    DiagramArrows Arrows,
    DiagramLine Line,
    int Width,
    bool ShowLabels,
    PropertyInfo? Style);
