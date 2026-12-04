using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>
/// Base opcional de una clase con <see cref="ExtendsPageAttribute"/> que, además de acciones, añade campos, columnas,
/// grupos, filtros o subpáginas a la página de otra extensión
/// (después, antes o al final de un elemento). Los campos pueden ser de la tabla de la página o de cualquiera de
/// sus extensiones de tabla (<see cref="ExtendsTableAttribute"/>). <typeparamref name="TEntity"/> es la tabla de la página.
/// </summary>
public abstract class PageExtension<TEntity> where TEntity : TableEntity
{
    protected abstract void Build(PageExtensionBuilder<TEntity> page);

    /// <summary>Ejecuta <c>Build</c> y devuelve lo declarado; lo llama el compilador de metadatos.</summary>
    public PageExtensionLayout BuildLayout()
    {
        var builder = new PageExtensionBuilder<TEntity>();
        Build(builder);
        return builder.ToLayout();
    }
}

/// <summary>Lo que una extensión de página añade a la página. Se funde con la disposición de la página al compilar.</summary>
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

    internal PageExtensionBuilder() { }

    /// <summary>
    /// Elementos detrás del elemento <paramref name="anchor"/> (un grupo, una subpágina, la tabla, una fila, una pestaña o un
    /// campo), en su mismo contenedor: <c>page.AddAfter("General", c =&gt; c.Group("Fleet", g =&gt; …))</c>. Junto a un campo
    /// solo van campos. El ancla puede ser de la página o de otra extensión de la que dependa esta.
    /// </summary>
    public PageExtensionBuilder<TEntity> AddAfter(string anchor, Action<ElementsBuilder<TEntity>> elements) => Place(anchor, ElementPosition.After, elements);

    /// <summary>Elementos delante del elemento <paramref name="anchor"/>, en su mismo contenedor.</summary>
    public PageExtensionBuilder<TEntity> AddBefore(string anchor, Action<ElementsBuilder<TEntity>> elements) => Place(anchor, ElementPosition.Before, elements);

    /// <summary>
    /// Elementos al principio del contenedor <paramref name="container"/>: una zona (<see cref="PageZones.Content"/>,
    /// <see cref="PageZones.Start"/>, <see cref="PageZones.End"/>), una fila, una pestaña o un grupo (dentro de un grupo,
    /// campos).
    /// </summary>
    public PageExtensionBuilder<TEntity> AddFirst(string container, Action<ElementsBuilder<TEntity>> elements) => Place(container, ElementPosition.First, elements);

    /// <summary>Elementos al final del contenedor <paramref name="container"/> (una zona, una fila, una pestaña o un grupo).</summary>
    public PageExtensionBuilder<TEntity> AddLast(string container, Action<ElementsBuilder<TEntity>> elements) => Place(container, ElementPosition.Last, elements);

    /// <summary>
    /// Cambia un elemento que ya está en la página, de la página o de otra extensión: <c>page.Modify("Statistics", m =&gt;
    /// m.Visible(false))</c>. No lo quita ni lo mueve; oculto sigue sirviendo de ancla.
    /// </summary>
    public PageExtensionBuilder<TEntity> Modify(string name, Action<ElementModifier> change)
    {
        var modifier = new ElementModifier();
        change(modifier);
        _modifications.Add(modifier.ToLayout(name));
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
    /// Una columna más en una lista. <typeparamref name="TSource"/> es la tabla de la página o una de sus extensiones de
    /// tabla. Sin <c>After</c>/<c>Before</c> va al final (<c>addlast</c>).
    /// </summary>
    public PlacedFieldBuilder AddColumn<TSource>(Expression<Func<TSource, object?>> selector) where TSource : TableEntity
    {
        var column = new PlacedFieldBuilder(ExpressionHelper.Property(selector));
        _columns.Add(column);
        return column;
    }

    /// <summary>
    /// Un campo más en una ficha o un FactBox. Con <see cref="PlacedFieldBuilder.After{TAnchor}"/> o <c>Before</c> se coloca
    /// junto a un campo que ya está en la página; con <see cref="PlacedFieldBuilder.InGroup"/>, al final de ese grupo; sin
    /// nada, al final del último grupo.
    /// </summary>
    public PlacedFieldBuilder AddField<TSource>(Expression<Func<TSource, object?>> selector) where TSource : TableEntity
    {
        var field = new PlacedFieldBuilder(ExpressionHelper.Property(selector));
        _fields.Add(field);
        return field;
    }

    /// <summary>Un grupo nuevo al final de la ficha (como <c>addlast(Content) { group(...) }</c>).</summary>
    public PageExtensionBuilder<TEntity> AddGroup(string caption, Action<PlacedGroupBuilder> fields)
    {
        var group = new PlacedGroupBuilder();
        fields(group);
        _groups.Add((caption, group));
        return this;
    }

    /// <summary>Un campo más en el panel de filtros de una lista.</summary>
    public FieldBuilder AddFilterField<TSource>(Expression<Func<TSource, object?>> selector) where TSource : TableEntity
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        _filterFields.Add(field);
        return field;
    }

    /// <summary>Una subpágina más en el contenido de una ficha.</summary>
    /// <summary>Añade una vista a la lista extendida (sus filtros pueden usar campos de las extensiones de tabla).</summary>
    public PageExtensionBuilder<TEntity> AddView(string caption, Action<ViewBuilder<TEntity>> filters)
    {
        var view = new ViewBuilder<TEntity>();
        filters(view);
        _views.Add(view.ToLayout(caption));
        return this;
    }

    public PartBuilder<TEntity> AddPart<TPart>() where TPart : PageDefinition
    {
        var part = new PartBuilder<TEntity>(typeof(TPart), PartArea.Content);
        _parts.Add(part);
        return part;
    }

    /// <summary>Un FactBox más en el panel lateral derecho.</summary>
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
    };
}

/// <summary>Los campos de un grupo añadido por una extensión de página; pueden ser de la tabla o de sus extensiones.</summary>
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

/// <summary>Un campo o columna añadido con su posición: después o antes de otro campo de la página, o al final de un grupo.</summary>
public sealed class PlacedFieldBuilder
{
    private readonly FieldBuilder _field;
    private PropertyInfo? _after;
    private PropertyInfo? _before;
    private string? _group;

    internal PlacedFieldBuilder(PropertyInfo property) => _field = new FieldBuilder(property);

    /// <summary>Detrás de ese campo de la página (<c>addafter</c>); el campo puede ser de la tabla o de otra extensión.</summary>
    public PlacedFieldBuilder After<TAnchor>(Expression<Func<TAnchor, object?>> anchor) where TAnchor : TableEntity { _after = ExpressionHelper.Property(anchor); return this; }

    /// <summary>Delante de ese campo de la página (<c>addbefore</c>).</summary>
    public PlacedFieldBuilder Before<TAnchor>(Expression<Func<TAnchor, object?>> anchor) where TAnchor : TableEntity { _before = ExpressionHelper.Property(anchor); return this; }

    /// <summary>Al final del grupo con ese título (<c>addlast(General)</c>); solo en fichas.</summary>
    public PlacedFieldBuilder InGroup(string caption) { _group = caption; return this; }

    public PlacedFieldBuilder Caption(string key) { _field.Caption(key); return this; }
    public PlacedFieldBuilder Control(FieldControl control) { _field.Control(control); return this; }
    public PlacedFieldBuilder Format(string format) { _field.Format(format); return this; }
    public PlacedFieldBuilder Width(int pixels) { _field.Width(pixels); return this; }
    public PlacedFieldBuilder ReadOnly(bool readOnly = true) { _field.ReadOnly(readOnly); return this; }
    // Las mismas opciones que un campo declarado en la propia página (15/10/2026: antes solo las cinco de arriba).
    public PlacedFieldBuilder Help(string text) { _field.Help(text); return this; }
    public PlacedFieldBuilder Placeholder(string text) { _field.Placeholder(text); return this; }
    public PlacedFieldBuilder Range(double min, double max, double step = 1) { _field.Range(min, max, step); return this; }
    public PlacedFieldBuilder Mask(string mask) { _field.Mask(mask); return this; }
    public PlacedFieldBuilder Importance(Pages.Importance importance) { _field.Importance(importance); return this; }
    public PlacedFieldBuilder FullWidth(bool fullWidth = true) { _field.FullWidth(fullWidth); return this; }
    public PlacedFieldBuilder Style(FieldStyle style) { _field.Style(style); return this; }
    public PlacedFieldBuilder Style<TEntity>(Func<TEntity, FieldStyle> selector) where TEntity : TableEntity { _field.Style(selector); return this; }

    internal PlacedFieldLayout ToLayout() => new(_field.ToLayout(), _after, _before, _group);
}

/// <summary>Un campo añadido por una extensión de página y dónde va.</summary>
public sealed record PlacedFieldLayout(PageFieldLayout Field, PropertyInfo? After, PropertyInfo? Before, string? Group);

/// <summary>Resultado de <c>Build</c> de una extensión de página; el compilador lo funde con la página.</summary>
public sealed record PageExtensionLayout(
    IReadOnlyList<PlacedFieldLayout> Columns,
    IReadOnlyList<PlacedFieldLayout> Fields,
    IReadOnlyList<PageGroupLayout> Groups,
    IReadOnlyList<PageFieldLayout> FilterFields,
    IReadOnlyList<PagePartLayout> Parts)
{
    /// <summary>Vistas que añade a la lista.</summary>
    public IReadOnlyList<ListViewLayout> Views { get; init; } = [];

    /// <summary>Elementos colocados con anclas (<c>AddAfter</c>, <c>AddBefore</c>, <c>AddFirst</c>, <c>AddLast</c>), en orden.</summary>
    public IReadOnlyList<PlacedElements> Placed { get; init; } = [];

    /// <summary>Cambios sobre elementos ya colocados (<c>Modify</c>), en orden; se aplican después de colocar.</summary>
    public IReadOnlyList<ElementModification> Modifications { get; init; } = [];
}
