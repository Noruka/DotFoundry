using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>
/// Optional base for a class with <see cref="ExtendsPageAttribute"/> that, besides actions, adds fields, columns, groups,
/// filters or parts to another extension's page (after, before or at the end of an element), moves what it already has and
/// changes its properties. The fields can belong to
/// the page's table or to any of its table extensions (<see cref="ExtendsTableAttribute"/>). <typeparamref name="TEntity"/>
/// is the page's table.
/// </summary>
public abstract class PageExtension<TEntity> where TEntity : TableEntity
{
    protected abstract void Build(PageExtensionBuilder<TEntity> page);

    /// <summary>Runs <c>Build</c> and returns the declaration; called by the metadata compiler.</summary>
    public PageExtensionLayout BuildLayout()
    {
        var builder = new PageExtensionBuilder<TEntity>();
        Build(builder);
        return builder.ToLayout();
    }
}

/// <summary>What a page extension adds to the page. Merged with the page layout at compile time.</summary>
public sealed class PageExtensionBuilder<TEntity> where TEntity : TableEntity
{
    private readonly List<PlacedFieldBuilder> _columns = [];
    private readonly List<PlacedFieldBuilder> _fields = [];
    private readonly List<(string Caption, PlacedGroupBuilder Group)> _groups = [];
    private readonly List<FieldBuilder> _filterFields = [];
    private readonly List<PartBuilder<TEntity>> _parts = [];
    private readonly List<ListViewLayout> _views = [];
    private readonly List<(string Anchor, ElementPosition Position, ElementsBuilder<TEntity> Elements)> _placed = [];
    private readonly List<ElementModification> _modifications = [];
    private readonly List<ElementMoveBuilder> _moves = [];

    internal PageExtensionBuilder() { }

    /// <summary>
    /// Elements after the element <paramref name="anchor"/> (a group, a part, the table, a row, a tab or a field), in the
    /// same container: <c>page.AddAfter("General", c =&gt; c.Group("Fleet", g =&gt; …))</c>. Next to a field only fields
    /// can go. The anchor can belong to the page or to another extension this one depends on.
    /// </summary>
    public PageExtensionBuilder<TEntity> AddAfter(string anchor, Action<ElementsBuilder<TEntity>> elements) => Place(anchor, ElementPosition.After, elements);

    /// <summary>Elements before the element <paramref name="anchor"/>, in the same container.</summary>
    public PageExtensionBuilder<TEntity> AddBefore(string anchor, Action<ElementsBuilder<TEntity>> elements) => Place(anchor, ElementPosition.Before, elements);

    /// <summary>
    /// Elements at the start of the container <paramref name="container"/>: a zone (<see cref="PageZones.Content"/>,
    /// <see cref="PageZones.Start"/>, <see cref="PageZones.End"/>), a row, a tab or a group (inside a group, fields).
    /// </summary>
    public PageExtensionBuilder<TEntity> AddFirst(string container, Action<ElementsBuilder<TEntity>> elements) => Place(container, ElementPosition.First, elements);

    /// <summary>Elements at the end of the container <paramref name="container"/> (a zone, a row, a tab or a group).</summary>
    public PageExtensionBuilder<TEntity> AddLast(string container, Action<ElementsBuilder<TEntity>> elements) => Place(container, ElementPosition.Last, elements);

    /// <summary>
    /// Changes an element already on the page, from the page or from another extension: <c>page.Modify("Statistics", m =&gt;
    /// m.Visible(false))</c>. It does not remove it (a hidden element is still an anchor); to move it, use <c>Move</c>.
    /// </summary>
    public PageExtensionBuilder<TEntity> Modify(string name, Action<ElementModifier> change)
    {
        var modifier = new ElementModifier();
        change(modifier);
        _modifications.Add(modifier.ToLayout(name));
        return this;
    }

    /// <summary>
    /// Changes a field or list column already on the page, selected by its property:
    /// <c>page.Modify&lt;Customer&gt;(c =&gt; c.CreditLimit, m =&gt; m.ReadOnly().Importance(Importance.Promoted))</c>.
    /// </summary>
    public PageExtensionBuilder<TEntity> Modify<TSource>(Expression<Func<TSource, object?>> field, Action<ElementModifier> change) where TSource : TableEntity
    {
        var property = ExpressionHelper.Property(field);
        var modifier = new ElementModifier();
        change(modifier);
        _modifications.Add(modifier.ToLayout(property.Name, property));
        return this;
    }

    /// <summary>
    /// Moves an element already on the page (a group, a part, a row, tabs, a tab, the table, or a field or column by its
    /// name), from the page or from another extension: <c>page.Move("Statistics").After("General")</c>. A field moves
    /// between groups and a column among the list's columns. Moves are applied after the added elements and before
    /// <c>Modify</c>.
    /// </summary>
    public ElementMoveBuilder Move(string name)
    {
        var move = new ElementMoveBuilder(new ElementRef(name, null));
        _moves.Add(move);
        return move;
    }

    /// <summary>Moves a field or list column selected by its property: <c>page.Move&lt;Customer&gt;(c =&gt; c.Phone).After&lt;Customer&gt;(c =&gt; c.Name)</c>.</summary>
    public ElementMoveBuilder Move<TSource>(Expression<Func<TSource, object?>> field) where TSource : TableEntity
    {
        var move = new ElementMoveBuilder(new ElementRef(null, ExpressionHelper.Property(field)));
        _moves.Add(move);
        return move;
    }

    /// <summary>Moves the elements <paramref name="names"/>, in that order, after the element <paramref name="anchor"/>.</summary>
    public PageExtensionBuilder<TEntity> MoveAfter(string anchor, params string[] names)
    {
        foreach (var name in names)
        {
            Move(name).After(anchor);
            anchor = name;
        }
        return this;
    }

    /// <summary>Moves the elements <paramref name="names"/>, in that order, before the element <paramref name="anchor"/>.</summary>
    public PageExtensionBuilder<TEntity> MoveBefore(string anchor, params string[] names)
    {
        foreach (var name in names) Move(name).Before(anchor);
        return this;
    }

    /// <summary>Moves the elements <paramref name="names"/>, in that order, to the start of the container <paramref name="container"/>.</summary>
    public PageExtensionBuilder<TEntity> MoveFirst(string container, params string[] names)
    {
        for (var i = 0; i < names.Length; i++)
        {
            if (i == 0) Move(names[i]).First(container);
            else Move(names[i]).After(names[i - 1]);
        }
        return this;
    }

    /// <summary>Moves the elements <paramref name="names"/>, in that order, to the end of the container <paramref name="container"/>.</summary>
    public PageExtensionBuilder<TEntity> MoveLast(string container, params string[] names)
    {
        foreach (var name in names) Move(name).Last(container);
        return this;
    }

    private PageExtensionBuilder<TEntity> Place(string anchor, ElementPosition position, Action<ElementsBuilder<TEntity>> build)
    {
        var elements = new ElementsBuilder<TEntity>();
        build(elements);
        _placed.Add((anchor, position, elements));
        return this;
    }

    /// <summary>
    /// One more column on a list. <typeparamref name="TSource"/> is the page's table or one of its table extensions.
    /// Without <c>After</c>/<c>Before</c> it goes at the end, or with <c>First()</c> at the start.
    /// </summary>
    public PlacedFieldBuilder AddColumn<TSource>(Expression<Func<TSource, object?>> selector) where TSource : TableEntity
    {
        var column = new PlacedFieldBuilder(ExpressionHelper.Property(selector));
        _columns.Add(column);
        return column;
    }

    /// <summary>
    /// One more field on a card or a FactBox. With <see cref="PlacedFieldBuilder.After{TAnchor}"/> or <c>Before</c> it is
    /// placed next to a field already on the page; with <see cref="PlacedFieldBuilder.InGroup"/>, at the end of that
    /// group; otherwise, at the end of the last group. With <see cref="PlacedFieldBuilder.First"/>, at the start of the
    /// group instead (of the first group when there is no <c>InGroup</c>).
    /// </summary>
    public PlacedFieldBuilder AddField<TSource>(Expression<Func<TSource, object?>> selector) where TSource : TableEntity
    {
        var field = new PlacedFieldBuilder(ExpressionHelper.Property(selector));
        _fields.Add(field);
        return field;
    }

    /// <summary>A new group at the end of the card.</summary>
    public PageExtensionBuilder<TEntity> AddGroup(string caption, Action<PlacedGroupBuilder> fields)
    {
        var group = new PlacedGroupBuilder();
        fields(group);
        _groups.Add((caption, group));
        return this;
    }

    /// <summary>One more field in a list's filter pane.</summary>
    public FieldBuilder AddFilterField<TSource>(Expression<Func<TSource, object?>> selector) where TSource : TableEntity
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        _filterFields.Add(field);
        return field;
    }

    /// <summary>Adds a view to the extended list (its filters can use fields of the table extensions).</summary>
    public PageExtensionBuilder<TEntity> AddView(string caption, Action<ViewBuilder<TEntity>> filters)
    {
        var view = new ViewBuilder<TEntity>();
        filters(view);
        _views.Add(view.ToLayout(caption));
        return this;
    }

    /// <summary>One more part in a card's content.</summary>
    public PartBuilder<TEntity> AddPart<TPart>() where TPart : PageDefinition
    {
        var part = new PartBuilder<TEntity>(typeof(TPart), PartArea.Content);
        _parts.Add(part);
        return part;
    }

    /// <summary>One more FactBox in the right side pane.</summary>
    public PartBuilder<TEntity> AddFactBox<TPart>() where TPart : PageDefinition
    {
        var part = new PartBuilder<TEntity>(typeof(TPart), PartArea.FactBox);
        _parts.Add(part);
        return part;
    }

    internal PageExtensionLayout ToLayout() => new(
        _columns.Select(c => c.ToLayout()).ToList(),
        _fields.Select(f => f.ToLayout()).ToList(),
        _groups.Select(g => new PageGroupLayout(g.Caption, g.Group.ToLayouts())).ToList(),
        _filterFields.Select(f => f.ToLayout()).ToList(),
        _parts.Select(p => p.ToLayout()).ToList())
    {
        Views = [.. _views],
        Placed = [.. _placed.Select(p => new PlacedElements(p.Anchor, p.Position, p.Elements.ToElements()))],
        Modifications = [.. _modifications],
        Moves = [.. _moves.Select(m => m.ToMove())],
    };
}

/// <summary>The fields of a group added by a page extension; they can belong to the table or to its extensions.</summary>
public sealed class PlacedGroupBuilder
{
    private readonly List<FieldBuilder> _fields = [];

    internal PlacedGroupBuilder() { }

    public FieldBuilder Field<TSource>(Expression<Func<TSource, object?>> selector) where TSource : TableEntity
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        _fields.Add(field);
        return field;
    }

    internal IReadOnlyList<PageFieldLayout> ToLayouts() => _fields.Select(f => f.ToLayout()).ToList();
}

/// <summary>A field or column added with its position: after or before another field of the page, or at the end of a group.</summary>
public sealed class PlacedFieldBuilder
{
    private readonly FieldBuilder _field;
    private PropertyInfo? _after;
    private PropertyInfo? _before;
    private string? _group;
    private bool _first;

    internal PlacedFieldBuilder(PropertyInfo property) => _field = new FieldBuilder(property);

    /// <summary>After that field of the page; the field can belong to the table or to another extension.</summary>
    public PlacedFieldBuilder After<TAnchor>(Expression<Func<TAnchor, object?>> anchor) where TAnchor : TableEntity { _after = ExpressionHelper.Property(anchor); return this; }

    /// <summary>Before that field of the page.</summary>
    public PlacedFieldBuilder Before<TAnchor>(Expression<Func<TAnchor, object?>> anchor) where TAnchor : TableEntity { _before = ExpressionHelper.Property(anchor); return this; }

    /// <summary>At the end of the group with that title; cards only.</summary>
    public PlacedFieldBuilder InGroup(string caption) { _group = caption; return this; }

    /// <summary>
    /// At the start instead of the end: the first column of a list, or the first field of its group (<c>InGroup</c>, or
    /// the first group). Not together with <c>After</c>/<c>Before</c>.
    /// </summary>
    public PlacedFieldBuilder First() { _first = true; return this; }

    public PlacedFieldBuilder Caption(string key) { _field.Caption(key); return this; }
    public PlacedFieldBuilder Control(FieldControl control) { _field.Control(control); return this; }
    public PlacedFieldBuilder Format(string format) { _field.Format(format); return this; }
    public PlacedFieldBuilder Width(int pixels) { _field.Width(pixels); return this; }
    public PlacedFieldBuilder ReadOnly(bool readOnly = true) { _field.ReadOnly(readOnly); return this; }
    public PlacedFieldBuilder Help(string text) { _field.Help(text); return this; }
    public PlacedFieldBuilder ToolTip(string text) { _field.ToolTip(text); return this; }
    public PlacedFieldBuilder Placeholder(string text) { _field.Placeholder(text); return this; }
    public PlacedFieldBuilder Range(double min, double max, double step = 1) { _field.Range(min, max, step); return this; }
    public PlacedFieldBuilder Mask(string mask) { _field.Mask(mask); return this; }
    public PlacedFieldBuilder Importance(Pages.Importance importance) { _field.Importance(importance); return this; }
    public PlacedFieldBuilder FullWidth(bool fullWidth = true) { _field.FullWidth(fullWidth); return this; }
    public PlacedFieldBuilder Style(FieldStyle style) { _field.Style(style); return this; }
    public PlacedFieldBuilder Style<TEntity>(Func<TEntity, FieldStyle> selector) where TEntity : TableEntity { _field.Style(selector); return this; }

    internal PlacedFieldLayout ToLayout() => new(_field.ToLayout(), _after, _before, _group) { First = _first };
}

/// <summary>A field added by a page extension and where it goes.</summary>
public sealed record PlacedFieldLayout(PageFieldLayout Field, PropertyInfo? After, PropertyInfo? Before, string? Group)
{
    /// <summary>At the start of the columns or of the group instead of at the end (<c>First()</c>).</summary>
    public bool First { get; init; }
}

/// <summary>Result of a page extension's <c>Build</c>; the compiler merges it with the page.</summary>
public sealed record PageExtensionLayout(
    IReadOnlyList<PlacedFieldLayout> Columns,
    IReadOnlyList<PlacedFieldLayout> Fields,
    IReadOnlyList<PageGroupLayout> Groups,
    IReadOnlyList<PageFieldLayout> FilterFields,
    IReadOnlyList<PagePartLayout> Parts)
{
    /// <summary>Views it adds to the list.</summary>
    public IReadOnlyList<ListViewLayout> Views { get; init; } = [];

    /// <summary>Elements placed with anchors (<c>AddAfter</c>, <c>AddBefore</c>, <c>AddFirst</c>, <c>AddLast</c>), in order.</summary>
    public IReadOnlyList<PlacedElements> Placed { get; init; } = [];

    /// <summary>Changes to elements already placed (<c>Modify</c>), in order; applied after placing and moving.</summary>
    public IReadOnlyList<ElementModification> Modifications { get; init; } = [];

    /// <summary>Elements moved (<c>Move</c>, <c>MoveAfter</c>, <c>MoveBefore</c>, <c>MoveFirst</c>, <c>MoveLast</c>), in order; applied after placing.</summary>
    public IReadOnlyList<ElementMove> Moves { get; init; } = [];
}
