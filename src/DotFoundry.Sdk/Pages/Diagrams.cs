using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>How nodes without a saved position are placed.</summary>
public enum DiagramArrangement
{
    /// <summary>In layers following the links (nodes without incoming links on the left); without links, in a grid.</summary>
    Layered,
    /// <summary>In a grid, in table order.</summary>
    Grid,
}

/// <summary>Direction in which the diagram's layers advance (and the arrows, in a layered diagram).</summary>
public enum DiagramDirection
{
    /// <summary>Layers from left to right.</summary>
    LeftToRight,
    /// <summary>Layers from top to bottom (an org chart).</summary>
    TopToBottom,
}

/// <summary>Node width.</summary>
public enum DiagramNodeSize
{
    /// <summary>Narrow (12 rem): only the title and one or two lines.</summary>
    Compact,
    /// <summary>Normal (16 rem).</summary>
    Medium,
    /// <summary>Wide (20 rem): for several fields or long texts.</summary>
    Wide,
}

/// <summary>Node shape (always a Blueprint Item; changes the border and background).</summary>
public enum DiagramNodeShape
{
    /// <summary>Card with border and shadow.</summary>
    Card,
    /// <summary>Card with strongly rounded corners.</summary>
    Rounded,
    /// <summary>No border, on a muted background.</summary>
    Plain,
}

/// <summary>Arrow routing.</summary>
public enum DiagramLine
{
    /// <summary>Horizontal and vertical segments at right angles.</summary>
    Orthogonal,
    /// <summary>Straight line between the two nodes.</summary>
    Straight,
    /// <summary>Smooth curve.</summary>
    Curved,
}

/// <summary>Arrowheads.</summary>
public enum DiagramArrows
{
    /// <summary>No arrowhead (a symmetric relationship).</summary>
    None,
    /// <summary>Arrowhead at the target.</summary>
    Forward,
    /// <summary>Arrowheads at both ends.</summary>
    Both,
}

/// <summary>Zoom the diagram opens with.</summary>
public enum DiagramZoom
{
    /// <summary>Fits all nodes without zooming beyond natural size.</summary>
    Fit,
    /// <summary>Natural size (100 %), with the whole diagram centered.</summary>
    Natural,
}

/// <summary>
/// Diagram page: a table's rows as draggable nodes, with links read from a link table or from a "parent" field of the
/// table itself. Rendered with Z.Blazor.Diagrams. Node positions are saved per company in
/// <c>dotfoundry.diagram_layout</c>; double-clicking a node opens its card. If a link table is declared together with
/// <see cref="DiagramBuilder{TNode}.Editable(bool)"/>, the user creates links by dragging from a node and deletes them
/// with Delete (with insert and delete permissions on that table).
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
    /// <summary>Maximum nodes loaded unless the page says otherwise (a diagram is not paged).</summary>
    public const int MaxNodes = 200;

    /// <summary>Absolute cap on a diagram's nodes.</summary>
    public const int MaxNodesLimit = 1000;

    /// <summary>Spacing between nodes of the same layer (or grid row), in unzoomed pixels.</summary>
    public const double NodeGap = 56;

    /// <summary>Spacing between layers (or grid columns), in unzoomed pixels.</summary>
    public const double LayerGap = 160;

    /// <summary>Margin around the whole diagram when fitting, in pixels.</summary>
    public const double Margin = 64;

    public const double MinZoom = 0.2;
    public const double MaxZoom = 2;
}

/// <summary>Declares a diagram: what each node shows and its shape, where links come from and how they are drawn, how nodes are placed and what the user can do.</summary>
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

    /// <summary>Field that gives the node its title (the name). Required.</summary>
    public DiagramBuilder<TNode> Title<TValue>(Expression<Func<TNode, TValue>> selector)
    {
        _title = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>
    /// Field that identifies the node for links (what the link table's source and target fields, or the parent field,
    /// store). Defaults to the table's primary key if it has a single field.
    /// </summary>
    public DiagramBuilder<TNode> Key<TValue>(Expression<Func<TNode, TValue>> selector)
    {
        _key = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>An extra field shown inside the node, under the title, with the appropriate control (<c>Control(FieldControl.Badge)</c>…).</summary>
    public FieldBuilder Field<TValue>(Expression<Func<TNode, TValue>> selector)
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        _fields.Add(field);
        return field;
    }

    /// <summary>Icon shown next to each node's title (<c>Icon.Building2</c>, see <see cref="Pages.Icon"/>).</summary>
    public DiagramBuilder<TNode> Icon([IconName] string name) { _icon = name; return this; }

    /// <summary>Field written in small text under the title (a code, a category).</summary>
    public DiagramBuilder<TNode> Subtitle<TValue>(Expression<Func<TNode, TValue>> selector)
    {
        _subtitle = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>
    /// Field rendered as a badge in the node header, to the right of the title (a status). An enum with
    /// <see cref="StyleAttribute"/> on its members gives each value its color.
    /// </summary>
    public FieldBuilder Badge<TValue>(Expression<Func<TNode, TValue>> selector)
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        field.Control(FieldControl.Badge);
        _badges.Add(field);
        return field;
    }

    /// <summary>
    /// Field that colors the node (a stripe on the border and the icon): the value's <see cref="FieldStyle"/>, from the enum
    /// member's <see cref="StyleAttribute"/> or, for a boolean, favorable when true. Colors come from the theme (primary,
    /// success, warning, danger, info), so they follow light and dark mode.
    /// </summary>
    public DiagramBuilder<TNode> Accent<TValue>(Expression<Func<TNode, TValue>> selector)
    {
        _accent = ExpressionHelper.Property(selector);
        return this;
    }

    /// <summary>Node width (normal by default).</summary>
    public DiagramBuilder<TNode> NodeSize(DiagramNodeSize size) { _nodeSize = size; return this; }

    /// <summary>Node shape (card by default).</summary>
    public DiagramBuilder<TNode> NodeShape(DiagramNodeShape shape) { _nodeShape = shape; return this; }

    /// <summary>Layer direction: left to right (the default) or top to bottom.</summary>
    public DiagramBuilder<TNode> Direction(DiagramDirection direction) { _direction = direction; return this; }

    /// <summary>
    /// Spacing when placing nodes, in unzoomed pixels: between nodes of a layer (<paramref name="betweenNodes"/>, 56 by
    /// default) and between layers (<paramref name="betweenLayers"/>, 160 by default). In a grid, between rows and columns.
    /// </summary>
    public DiagramBuilder<TNode> Spacing(double betweenNodes, double betweenLayers)
    {
        _nodeGap = Math.Clamp(betweenNodes, 0, 1000);
        _layerGap = Math.Clamp(betweenLayers, 0, 1000);
        return this;
    }

    /// <summary>Margin around the whole diagram when fitting (64 pixels by default).</summary>
    public DiagramBuilder<TNode> Margin(double pixels) { _margin = Math.Clamp(pixels, 0, 500); return this; }

    /// <summary>Zoom it opens with (fit by default) and, optionally, the minimum and maximum the mouse wheel allows (0.2 and 2).</summary>
    public DiagramBuilder<TNode> Zoom(DiagramZoom initial, double? min = null, double? max = null)
    {
        _zoom = initial;
        if (min is { } lower) _minZoom = Math.Clamp(lower, 0.05, 1);
        if (max is { } upper) _maxZoom = Math.Clamp(upper, 1, 10);
        return this;
    }

    /// <summary>With <c>false</c>, the zoom is fixed (no wheel, no fit).</summary>
    public DiagramBuilder<TNode> Zoomable(bool zoomable = true) { _zoomable = zoomable; return this; }

    /// <summary>With <c>false</c>, nodes cannot be dragged (no saved positions, no "Arrange"): a read-only diagram.</summary>
    public DiagramBuilder<TNode> Movable(bool movable = true) { _movable = movable; return this; }

    /// <summary>With <c>false</c>, only one node can be selected at a time (no Shift or selection box).</summary>
    public DiagramBuilder<TNode> MultiSelect(bool multiSelect = true) { _multiSelect = multiSelect; return this; }

    /// <summary>Card opened when double-clicking a node; by default, the table's first card.</summary>
    public DiagramBuilder<TNode> CardPage<TPage>() where TPage : CardPage<TNode>
    {
        _cardPage = typeof(TPage);
        return this;
    }

    /// <summary>
    /// Links from a separate table: each row is an arrow from the node whose <see cref="Key{TValue}"/> equals
    /// <paramref name="from"/> to the one that equals <paramref name="to"/> (an org chart with a reporting table, a customer
    /// network). Both fields must have the type of the node's key field.
    /// </summary>
    public DiagramLinkBuilder Links<TLink>(Expression<Func<TLink, object?>> from, Expression<Func<TLink, object?>> to) where TLink : TableEntity
    {
        _links = new DiagramLinkBuilder(typeof(TLink), ExpressionHelper.Property(from), ExpressionHelper.Property(to));
        _parent = null;
        return _links;
    }

    /// <summary>
    /// Links from a field of the table itself that points to the parent node (a customer hierarchy): an arrow from the
    /// parent to each child. The field must have the type of the node's key field (nullable for the roots).
    /// </summary>
    public DiagramBuilder<TNode> Parent<TValue>(Expression<Func<TNode, TValue>> selector)
    {
        _parent = ExpressionHelper.Property(selector);
        _links = null;
        return this;
    }

    /// <summary>Fixed filter on the nodes (only active customers), with the same operators as widgets.</summary>
    public DiagramBuilder<TNode> Where<TValue>(Expression<Func<TNode, TValue>> field, FilterOperator op, object? value = null, object? valueEnd = null)
    {
        _filters.Add(new WidgetFilter(ExpressionHelper.Property(field), op, value, valueEnd));
        return this;
    }

    /// <summary>Fixed filter on the nodes in filter syntax (<c>"&lt;&gt;Closed"</c>, <c>"-CY..t"</c>).</summary>
    public DiagramBuilder<TNode> Where<TValue>(Expression<Func<TNode, TValue>> field, string filter)
        => Where(field, FilterOperator.Matches, filter);

    /// <summary>Order in which nodes are read (and placed); by default, primary key order.</summary>
    public DiagramBuilder<TNode> OrderBy<TValue>(Expression<Func<TNode, TValue>> selector, bool descending = false)
    {
        _orderBy = ExpressionHelper.Property(selector);
        _descending = descending;
        return this;
    }

    /// <summary>How nodes without a saved position are placed (by default in layers following the links).</summary>
    public DiagramBuilder<TNode> Arrangement(DiagramArrangement arrangement) { _arrangement = arrangement; return this; }

    /// <summary>Maximum number of nodes loaded (1 to 1000; 200 by default). A diagram is not paged.</summary>
    public DiagramBuilder<TNode> MaxNodes(int count)
    {
        _maxNodes = Math.Clamp(count, 1, DiagramDefaults.MaxNodesLimit);
        return this;
    }

    /// <summary>
    /// The user can create links by dragging from one node to another and delete the selected link with Delete. Only with
    /// a link table (<see cref="Links{TLink}"/>); each change inserts or deletes a row with that table's permissions.
    /// </summary>
    public DiagramBuilder<TNode> Editable(bool editable = true) => Editable(editable, editable);

    /// <summary>Separately: create links by dragging (<paramref name="create"/>) and delete the selected one (<paramref name="delete"/>).</summary>
    public DiagramBuilder<TNode> Editable(bool create, bool delete)
    {
        _createLinks = create;
        _deleteLinks = delete;
        return this;
    }

    /// <summary>FactBox in the right side panel that follows the selected node.</summary>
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

/// <summary>How each link of a link table is shown and which card it opens.</summary>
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

    /// <summary>Field of the link row written on the arrow (a relationship type).</summary>
    public DiagramLinkBuilder Label<TLink, TValue>(Expression<Func<TLink, TValue>> selector) where TLink : TableEntity
    {
        var property = ExpressionHelper.Property(selector);
        if (!property.DeclaringType!.IsAssignableFrom(_linkTable))
            throw new ArgumentException($"'{property.Name}' is not a property of {_linkTable.Name}.", nameof(selector));
        _label = property;
        return this;
    }

    /// <summary>Card of the link row, opened by double-clicking the arrow.</summary>
    public DiagramLinkBuilder CardPage<TPage>() where TPage : PageDefinition
    {
        _cardPage = typeof(TPage);
        return this;
    }

    /// <summary>With <c>false</c>, the arrow has no head (a symmetric relationship); same as <see cref="Arrows"/> with <see cref="DiagramArrows.None"/>.</summary>
    public DiagramLinkBuilder Directed(bool directed = true) => Arrows(directed ? DiagramArrows.Forward : DiagramArrows.None);

    /// <summary>Arrowheads: at the target (the default), at both ends or none.</summary>
    public DiagramLinkBuilder Arrows(DiagramArrows arrows) { _arrows = arrows; return this; }

    /// <summary>Routing: right-angled (the default), straight or curved.</summary>
    public DiagramLinkBuilder Line(DiagramLine line) { _line = line; return this; }

    /// <summary>Stroke width in pixels (1 to 6; 2 by default).</summary>
    public DiagramLinkBuilder Width(int pixels) { _width = Math.Clamp(pixels, 1, 6); return this; }

    /// <summary>With <c>false</c>, no label is written even with <see cref="Label{TLink,TValue}"/> (it stays in the tooltip and card).</summary>
    public DiagramLinkBuilder Labels(bool show = true) { _labels = show; return this; }

    /// <summary>
    /// Field of the link row that colors the arrow: its value's <see cref="FieldStyle"/> (from the enum member's
    /// <see cref="StyleAttribute"/>, or favorable for a true boolean), with theme colors. Usually the same field as the label.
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

/// <summary>Immutable result of a diagram's <c>Build</c>: what the runtime reads and the UI engine renders.</summary>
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
    /// <summary>Whether the user can create or delete links from the canvas (either one).</summary>
    public bool EditableLinks => Editable || DeletableLinks;
}

/// <summary>How each node is rendered: size, shape, subtitle, header badges and the field that colors it.</summary>
public sealed record DiagramNodeLayout(DiagramNodeSize Size, DiagramNodeShape Shape, PropertyInfo? Subtitle, IReadOnlyList<PageFieldLayout> Badges, PropertyInfo? Accent);

/// <summary>The canvas: placement direction and spacing, margin and zoom, and what the user can do.</summary>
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

/// <summary>The links of a diagram read from a separate table: source, target, label, card and arrow style.</summary>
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
