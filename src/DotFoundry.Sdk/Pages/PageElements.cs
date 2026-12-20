using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>
/// The three zones of a page: the content in the center and the left (<see cref="Start"/>) and right
/// (<see cref="End"/>, the FactBoxes) side panes. Their names are anchors for <c>AddFirst</c>/<c>AddLast</c> in a page
/// extension.
/// </summary>
public static class PageZones
{
    public const string Content = "Content";
    public const string Start = "Start";
    public const string End = "End";

    /// <summary>The default name of a list's main table (<see cref="ElementsBuilder{TEntity}.Repeater"/>).</summary>
    public const string Repeater = "Repeater";

    public static bool IsZone(string name) => name is Content or Start or End;
}

/// <summary>
/// An element of a page layout: a group of fields, a part, a list's main table, a row with columns or a set of tabs.
/// Each has a name unique within the page, which is the anchor an extension uses to place things next to it
/// (<c>AddAfter</c>, <c>AddBefore</c>, <c>AddFirst</c>, <c>AddLast</c>) or to change it (<c>Modify</c>), and the key
/// the user personalizes it by.
/// </summary>
public abstract record PageElement(string Name)
{
    /// <summary>Columns it spans inside a row (<see cref="RowElement"/>), out of 12; outside a row, always 12.</summary>
    public int Span { get; init; } = 12;

    /// <summary>Whether the developer set the name (<c>.Name("…")</c>) instead of deriving it from the caption, property or class.</summary>
    public bool ExplicitName { get; init; }

    /// <summary>Hidden by an extension (<c>Modify(name, m =&gt; m.Visible(false))</c>): not rendered.</summary>
    public bool Hidden { get; init; }
}

/// <summary>A group of fields. On a card it is editable; on a list it shows the selected row, read-only.</summary>
public sealed record GroupElement(string Name, PageGroupLayout Group) : PageElement(Name);

/// <summary>A part (<see cref="ListPartPage{TEntity}"/> or <see cref="FactBoxPage{TEntity}"/>) linked to the page.</summary>
public sealed record PartElement(string Name, PagePartLayout Part) : PageElement(Name);

/// <summary>A list's main table (its columns are <see cref="PageLayout.Columns"/>); one per page.</summary>
public sealed record RepeaterElement(string Name) : PageElement(Name);

/// <summary>A single field that an extension adds inside a group; outside a group it is an error (<c>DF0024</c>).</summary>
public sealed record FieldElement(string Name, PageFieldLayout Field) : PageElement(Name);

/// <summary>A row with a 12-column grid: each child spans its <see cref="PageElement.Span"/>.</summary>
public sealed record RowElement(string Name, IReadOnlyList<PageElement> Children) : PageElement(Name);

/// <summary>A set of tabs; each one (<see cref="TabElement"/>) contains elements.</summary>
public sealed record TabsElement(string Name, IReadOnlyList<TabElement> Tabs) : PageElement(Name);

/// <summary>A tab of <see cref="TabsElement"/>: its title and its elements.</summary>
public sealed record TabElement(string Name, string Caption, IReadOnlyList<PageElement> Children) : PageElement(Name);

/// <summary>Something the builder turns into an element when <c>Build</c> ends (options are set after adding it).</summary>
internal interface IElementSource
{
    PageElement ToElement();
}

/// <summary>
/// The elements of a zone, a row or a tab, in declaration order. Used by pages (<c>page.Content(c =&gt; …)</c>,
/// <c>page.Start(…)</c>, <c>page.End(…)</c>) and page extensions (<c>page.AddAfter("General", c =&gt; …)</c>).
/// </summary>
public sealed class ElementsBuilder<TEntity> where TEntity : TableEntity
{
    private readonly List<IElementSource> _items = [];

    internal ElementsBuilder() { }

    internal int Count => _items.Count;

    internal void Insert(int index, IElementSource item) => _items.Insert(index, item);

    internal void Add(IElementSource item) => _items.Add(item);

    /// <summary>A group of fields. Its name is the caption, unless another is set with <see cref="GroupBuilder{TEntity}.Name"/>.</summary>
    public GroupBuilder<TEntity> Group(string caption, Action<GroupBuilder<TEntity>> fields)
    {
        var group = new GroupBuilder<TEntity>(caption);
        fields(group);
        _items.Add(group);
        return group;
    }

    /// <summary>
    /// A part: a <see cref="ListPartPage{TEntity}"/> or a <see cref="FactBoxPage{TEntity}"/>, linked with
    /// <c>.Link(...)</c>. Its name is the page's class name.
    /// </summary>
    public PartBuilder<TEntity> Part<TPart>() where TPart : PageDefinition
    {
        var part = new PartBuilder<TEntity>(typeof(TPart), PartArea.Content);
        _items.Add(part);
        return part;
    }

    /// <summary>A list's main table, to place it among other elements. If not declared, it goes first.</summary>
    public ElementBuilder<TEntity> Repeater(string name = PageZones.Repeater)
    {
        var element = new ElementBuilder<TEntity>(name, _ => new RepeaterElement(name));
        _items.Add(element);
        return element;
    }

    /// <summary>A row with columns: each element inside spans its <c>.Span(n)</c> out of 12 (full width on narrow screens).</summary>
    public ElementBuilder<TEntity> Row(string name, Action<ElementsBuilder<TEntity>> children)
    {
        var inner = new ElementsBuilder<TEntity>();
        children(inner);
        var element = new ElementBuilder<TEntity>(name, n => new RowElement(n, inner.ToElements()));
        _items.Add(element);
        return element;
    }

    /// <summary>A set of tabs: <c>c.Tabs("Detail", t =&gt; { t.Tab("Sales", s =&gt; …); t.Tab("Service", s =&gt; …); })</c>.</summary>
    public ElementBuilder<TEntity> Tabs(string name, Action<TabsBuilder<TEntity>> tabs)
    {
        var inner = new TabsBuilder<TEntity>();
        tabs(inner);
        var element = new ElementBuilder<TEntity>(name, n => new TabsElement(n, inner.ToTabs()));
        _items.Add(element);
        return element;
    }

    /// <summary>
    /// One more tab, in an extension that adds it to an existing set of tabs
    /// (<c>page.AddLast("Detail", c =&gt; c.Tab("Fleet", t =&gt; …))</c>). Outside a set of tabs it is <c>DF0024</c>.
    /// </summary>
    public ElementBuilder<TEntity> Tab(string caption, Action<ElementsBuilder<TEntity>> children)
    {
        var inner = new ElementsBuilder<TEntity>();
        children(inner);
        var tab = new ElementBuilder<TEntity>(caption, n => new TabElement(n, caption, inner.ToElements()), derivedName: true);
        _items.Add(tab);
        return tab;
    }

    /// <summary>
    /// A field, in an extension that places it inside a group (<c>page.AddFirst("General", c =&gt; c.Field(x =&gt; x.Email))</c>)
    /// or next to another field. Outside a group it is <c>DF0024</c>.
    /// </summary>
    public FieldBuilder Field<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        _items.Add(new FieldSource(field));
        return field;
    }

    /// <summary>A field of a table extension (<c>c.Field&lt;CustomerFleet&gt;(f =&gt; f.FleetManager)</c>).</summary>
    public FieldBuilder Field<TSource>(Expression<Func<TSource, object?>> selector) where TSource : TableEntity
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        _items.Add(new FieldSource(field));
        return field;
    }

    internal IReadOnlyList<PageElement> ToElements() => [.. _items.Select(i => i.ToElement())];

    private sealed class FieldSource(FieldBuilder field) : IElementSource
    {
        public PageElement ToElement()
        {
            var layout = field.ToLayout();
            return new FieldElement(layout.ElementName, layout) { ExplicitName = layout.Name is not null };
        }
    }
}

/// <summary>The tabs of an <see cref="ElementsBuilder{TEntity}.Tabs"/>.</summary>
public sealed class TabsBuilder<TEntity> where TEntity : TableEntity
{
    private readonly List<ElementBuilder<TEntity>> _tabs = [];

    internal TabsBuilder() { }

    /// <summary>A tab with its elements; its name is the caption, unless <c>.Name("…")</c> is used.</summary>
    public ElementBuilder<TEntity> Tab(string caption, Action<ElementsBuilder<TEntity>> children)
    {
        var inner = new ElementsBuilder<TEntity>();
        children(inner);
        var tab = new ElementBuilder<TEntity>(caption, n => new TabElement(n, caption, inner.ToElements()), derivedName: true);
        _tabs.Add(tab);
        return tab;
    }

    internal IReadOnlyList<TabElement> ToTabs() => [.. _tabs.Select(t => (TabElement)t.ToElement())];
}

/// <summary>The common options of a row, a set of tabs, a tab or the main table.</summary>
public sealed class ElementBuilder<TEntity> : IElementSource where TEntity : TableEntity
{
    private readonly Func<string, PageElement> _create;
    private readonly bool _derivedName;
    private string _name;
    private bool _explicitName;
    private int _span = 12;

    internal ElementBuilder(string name, Func<string, PageElement> create, bool derivedName = false)
    {
        _name = name;
        _create = create;
        _derivedName = derivedName;
        _explicitName = !derivedName;
    }

    /// <summary>Another name (the anchor for extensions and the personalization key).</summary>
    public ElementBuilder<TEntity> Name(string name) { _name = name; _explicitName = true; return this; }

    /// <summary>Columns it spans inside a row, from 1 to 12.</summary>
    public ElementBuilder<TEntity> Span(int columns) { _span = columns; return this; }

    PageElement IElementSource.ToElement() => ToElement();

    internal PageElement ToElement() => _create(_name) with { Span = _span, ExplicitName = _explicitName };
}

/// <summary>
/// Base of the page builders: the content and the two side panes as trees of named elements.
/// <see cref="ListBuilder{TEntity}"/> and <see cref="CardBuilder{TEntity}"/> derive from it and add their own options
/// (columns, paging, views; groups and card layout).
/// </summary>
public abstract class PageBuilder<TEntity> where TEntity : TableEntity
{
    private protected readonly ElementsBuilder<TEntity> ContentElements = new();
    private protected readonly ElementsBuilder<TEntity> StartElements = new();
    private protected readonly ElementsBuilder<TEntity> EndElements = new();

    private protected PageBuilder() { }

    /// <summary>Content elements, in the center of the page, after those already declared.</summary>
    public PageBuilder<TEntity> Content(Action<ElementsBuilder<TEntity>> elements) { elements(ContentElements); return this; }

    /// <summary>Elements of the collapsible left side pane: parts (FactBoxes and ListParts).</summary>
    public PageBuilder<TEntity> Start(Action<ElementsBuilder<TEntity>> elements) { elements(StartElements); return this; }

    /// <summary>Elements of the collapsible right side pane (the FactBoxes): parts.</summary>
    public PageBuilder<TEntity> End(Action<ElementsBuilder<TEntity>> elements) { elements(EndElements); return this; }

    /// <summary>Puts the declared tree into <paramref name="layout"/> and derives the groups and parts from it.</summary>
    private protected PageLayout WithElements(PageLayout layout, IReadOnlyList<PageElement> content) =>
        PageLayoutTree.Normalize(layout with { Content = content, Start = StartElements.ToElements(), End = EndElements.ToElements() });
}

/// <summary>
/// What <c>Modify</c> changes on an element already placed (by the page or by another extension). <c>Caption</c> and
/// <c>Visible</c> apply to every element, <c>Collapsed</c> to groups and <c>Span</c> to elements in a row; <c>ReadOnly</c>,
/// <c>Importance</c>, <c>Width</c>, <c>Help</c> and <c>ToolTip</c> only to fields and list columns (elsewhere they are <c>DF0028</c>).
/// </summary>
public sealed class ElementModifier
{
    internal string? CaptionValue { get; private set; }
    internal bool? VisibleValue { get; private set; }
    internal bool? CollapsedValue { get; private set; }
    internal int? SpanValue { get; private set; }
    internal bool? ReadOnlyValue { get; private set; }
    internal Pages.Importance? ImportanceValue { get; private set; }
    internal int? WidthValue { get; private set; }
    internal string? HelpValue { get; private set; }
    internal string? ToolTipValue { get; private set; }

    internal ElementModifier() { }

    /// <summary>Another title (of a group, a part, a tab, a field or a column).</summary>
    public ElementModifier Caption(string caption) { CaptionValue = caption; return this; }

    /// <summary>
    /// Shows or hides it; a hidden element is not rendered but is still an anchor. A hidden list column is not shown
    /// anywhere (list, Excel export, personalization), so the user cannot show it again.
    /// </summary>
    public ElementModifier Visible(bool visible) { VisibleValue = visible; return this; }

    /// <summary>A group that starts collapsed (or expanded).</summary>
    public ElementModifier Collapsed(bool collapsed = true) { CollapsedValue = collapsed; return this; }

    /// <summary>The columns it spans inside its row.</summary>
    public ElementModifier Span(int columns) { SpanValue = columns; return this; }

    /// <summary>
    /// A field or column that cannot be edited on this page (or, with <c>false</c>, that can again). The table's rules and
    /// permissions still apply: a calculated field stays read-only.
    /// </summary>
    public ElementModifier ReadOnly(bool readOnly = true) { ReadOnlyValue = readOnly; return this; }

    /// <summary>How prominent the field is (<see cref="Pages.Importance"/>).</summary>
    public ElementModifier Importance(Pages.Importance importance) { ImportanceValue = importance; return this; }

    /// <summary>The width of the column, in pixels.</summary>
    public ElementModifier Width(int pixels) { WidthValue = pixels; return this; }

    /// <summary>The help text of the field (a translation key, like any text).</summary>
    public ElementModifier Help(string text) { HelpValue = text; return this; }

    /// <summary>The tooltip of the field's caption or column header (a translation key, like any text).</summary>
    public ElementModifier ToolTip(string text) { ToolTipValue = text; return this; }

    internal ElementModification ToLayout(string name, PropertyInfo? field = null) =>
        new(name, CaptionValue, VisibleValue, CollapsedValue, SpanValue)
        {
            Field = field,
            ReadOnly = ReadOnlyValue,
            Importance = ImportanceValue,
            Width = WidthValue,
            Help = HelpValue,
            ToolTip = ToolTipValue,
        };
}

/// <summary>A <c>Modify</c> change on the element <paramref name="Name"/>.</summary>
public sealed record ElementModification(string Name, string? Caption, bool? Visible, bool? Collapsed, int? Span)
{
    /// <summary>The field it changes when it was selected by its property (<c>Modify&lt;T&gt;(x =&gt; x.Field, …)</c>); null when selected by name.</summary>
    public PropertyInfo? Field { get; init; }

    /// <summary>Read-only on the page, or editable again; null leaves it as it is.</summary>
    public bool? ReadOnly { get; init; }

    /// <summary>Another importance; null leaves it as it is.</summary>
    public Pages.Importance? Importance { get; init; }

    /// <summary>Another width in pixels; null leaves it as it is.</summary>
    public int? Width { get; init; }

    /// <summary>Another help text; null leaves it as it is.</summary>
    public string? Help { get; init; }

    /// <summary>Another tooltip; null leaves it as it is.</summary>
    public string? ToolTip { get; init; }

    /// <summary>The element it changes, by name or by field.</summary>
    public ElementRef Target => new(Field is null ? Name : null, Field);
}

/// <summary>
/// An element of a page as an extension refers to it: by its name (a group, a part, a row, tabs, a tab, the table, or a
/// field or column by its name) or, for a field or column, by its property.
/// </summary>
public sealed record ElementRef(string? Name, PropertyInfo? Property)
{
    public override string ToString() => Name ?? $"{Property?.DeclaringType?.Name}.{Property?.Name}";
}

/// <summary>
/// An element that a page extension moves (<c>Move</c>, <c>MoveAfter</c>, <c>MoveBefore</c>, <c>MoveFirst</c>,
/// <c>MoveLast</c>): after or before <paramref name="Anchor"/>, or at the start or end of the container
/// <paramref name="Anchor"/>. <paramref name="Anchor"/> is null when the move does not say where (<c>DF0027</c>).
/// </summary>
public sealed record ElementMove(ElementRef Element, ElementRef? Anchor, ElementPosition Position);

/// <summary>Where <c>page.Move(…)</c> puts the element: one of its methods must be called.</summary>
public sealed class ElementMoveBuilder
{
    private readonly ElementRef _element;
    private ElementRef? _anchor;
    private ElementPosition _position;

    internal ElementMoveBuilder(ElementRef element) => _element = element;

    /// <summary>After the element <paramref name="anchor"/>, in its container.</summary>
    public void After(string anchor) => Set(new(anchor, null), ElementPosition.After);

    /// <summary>After that field or column of the page (of the table or of one of its extensions).</summary>
    public void After<TAnchor>(Expression<Func<TAnchor, object?>> anchor) where TAnchor : TableEntity
        => Set(new(null, ExpressionHelper.Property(anchor)), ElementPosition.After);

    /// <summary>Before the element <paramref name="anchor"/>, in its container.</summary>
    public void Before(string anchor) => Set(new(anchor, null), ElementPosition.Before);

    /// <summary>Before that field or column of the page.</summary>
    public void Before<TAnchor>(Expression<Func<TAnchor, object?>> anchor) where TAnchor : TableEntity
        => Set(new(null, ExpressionHelper.Property(anchor)), ElementPosition.Before);

    /// <summary>
    /// At the start of the container <paramref name="container"/>: a zone, a row, a tab or tabs; a group, for a field; the
    /// list's table (<see cref="PageZones.Repeater"/>), for a column.
    /// </summary>
    public void First(string container) => Set(new(container, null), ElementPosition.First);

    /// <summary>At the end of the container <paramref name="container"/>.</summary>
    public void Last(string container) => Set(new(container, null), ElementPosition.Last);

    private void Set(ElementRef anchor, ElementPosition position)
    {
        _anchor = anchor;
        _position = position;
    }

    internal ElementMove ToMove() => new(_element, _anchor, _position);
}

/// <summary>Where an extension places its elements relative to the anchor.</summary>
public enum ElementPosition
{
    /// <summary>After the element, in the same container.</summary>
    After,
    /// <summary>Before the element, in the same container.</summary>
    Before,
    /// <summary>At the start of the container (a zone, a group, a row or a tab).</summary>
    First,
    /// <summary>At the end of the container.</summary>
    Last,
}

/// <summary>Elements that an extension places next to the anchor <paramref name="Anchor"/>.</summary>
public sealed record PlacedElements(string Anchor, ElementPosition Position, IReadOnlyList<PageElement> Elements);

/// <summary>
/// Helpers for a page's element tree: completing a layout that has none and deriving <see cref="PageLayout.Groups"/> and
/// <see cref="PageLayout.Parts"/> from it, which are still what the API, reports and personalization read.
/// </summary>
public static class PageLayoutTree
{
    /// <summary>
    /// If the layout has no tree (a FactBox, a diagram, a calendar), builds one from its groups and parts: the content's
    /// groups and parts, in that order, and the FactBoxes in the right pane. Then derives the groups and parts from the
    /// tree again, each part with the area of the zone it is in.
    /// </summary>
    public static PageLayout Normalize(PageLayout layout)
    {
        if (layout.Content.Count == 0 && layout.Start.Count == 0 && layout.End.Count == 0)
        {
            layout = layout with
            {
                Content = [.. layout.Groups.Select(g => (PageElement)new GroupElement(g.Caption, g)),
                    .. layout.Parts.Where(p => p.Area == PartArea.Content).Select(p => new PartElement(p.ElementName, p) { ExplicitName = p.Name is not null })],
                Start = [.. layout.Parts.Where(p => p.Area == PartArea.Start).Select(p => new PartElement(p.ElementName, p) { ExplicitName = p.Name is not null })],
                End = [.. layout.Parts.Where(p => p.Area == PartArea.FactBox).Select(p => new PartElement(p.ElementName, p) { ExplicitName = p.Name is not null })],
            };
        }
        var content = Areas(layout.Content, PartArea.Content);
        var start = Areas(layout.Start, PartArea.Start);
        var end = Areas(layout.End, PartArea.FactBox);
        return layout with
        {
            Content = content,
            Start = start,
            End = end,
            Groups = [.. Flatten(content).OfType<GroupElement>().Where(g => !g.Hidden).Select(g => g.Group)],
            Parts = [.. Flatten(content).Concat(Flatten(start)).Concat(Flatten(end)).OfType<PartElement>().Where(p => !p.Hidden).Select(p => p.Part)],
        };
    }

    /// <summary>All elements of the tree, depth-first and in order (a row's or tab's children after it).</summary>
    public static IEnumerable<PageElement> Flatten(IEnumerable<PageElement> elements)
    {
        foreach (var element in elements)
        {
            yield return element;
            var children = element switch
            {
                RowElement row => row.Children,
                TabsElement tabs => tabs.Tabs,
                TabElement tab => tab.Children,
                _ => [],
            };
            foreach (var child in Flatten(children)) yield return child;
        }
    }

    /// <summary>All elements of the three zones.</summary>
    public static IEnumerable<PageElement> All(PageLayout layout) => Flatten(layout.Content).Concat(Flatten(layout.Start)).Concat(Flatten(layout.End));

    /// <summary>The children of a container, or null if the element contains no others.</summary>
    public static IReadOnlyList<PageElement>? Children(PageElement element) => element switch
    {
        RowElement row => row.Children,
        TabsElement tabs => tabs.Tabs,
        TabElement tab => tab.Children,
        _ => null,
    };

    /// <summary>The same container with other children.</summary>
    public static PageElement WithChildren(PageElement element, IReadOnlyList<PageElement> children) => element switch
    {
        RowElement row => row with { Children = children },
        TabsElement tabs => tabs with { Tabs = [.. children.OfType<TabElement>()] },
        TabElement tab => tab with { Children = children },
        _ => element,
    };

    // Each part takes the area of its zone (a FactBox in the left pane is Start), which is what PageParts and the API see.
    private static IReadOnlyList<PageElement> Areas(IReadOnlyList<PageElement> elements, PartArea area) =>
        [.. elements.Select(e => e switch
        {
            PartElement part => part with { Part = part.Part with { Area = area } },
            _ when Children(e) is { } children => WithChildren(e, Areas(children, area)),
            _ => e,
        })];
}
