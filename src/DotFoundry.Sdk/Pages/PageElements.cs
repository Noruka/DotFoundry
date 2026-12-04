using System.Linq.Expressions;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>
/// Las tres zonas de una página (25/11/2026): el contenido en el centro y los paneles laterales izquierdo
/// (<see cref="Start"/>) y derecho (<see cref="End"/>, los FactBoxes). Sus nombres sirven de ancla para
/// <c>AddFirst</c>/<c>AddLast</c> en una extensión de página.
/// </summary>
public static class PageZones
{
    public const string Content = "Content";
    public const string Start = "Start";
    public const string End = "End";

    /// <summary>El nombre por defecto de la tabla principal de una lista (<see cref="ElementsBuilder{TEntity}.Repeater"/>).</summary>
    public const string Repeater = "Repeater";

    public static bool IsZone(string name) => name is Content or Start or End;
}

/// <summary>
/// Un elemento de la disposición de una página (25/11/2026): un grupo de campos, una subpágina, la tabla principal de una
/// lista, una fila con columnas o unas pestañas. Cada uno tiene un nombre único en la página, que es el ancla con la que una
/// extensión coloca cosas a su lado (<c>AddAfter</c>, <c>AddBefore</c>, <c>AddFirst</c>, <c>AddLast</c>) o lo cambia
/// (<c>Modify</c>), y la clave con la que el usuario lo personaliza.
/// </summary>
public abstract record PageElement(string Name)
{
    /// <summary>Columnas que ocupa dentro de una fila (<see cref="RowElement"/>), de 12; fuera de una fila, siempre 12.</summary>
    public int Span { get; init; } = 12;

    /// <summary>Si el nombre lo puso el desarrollador (<c>.Name("…")</c>) en vez de salir del caption, la propiedad o la clase.</summary>
    public bool ExplicitName { get; init; }

    /// <summary>Oculto por una extensión (<c>Modify(nombre, m =&gt; m.Visible(false))</c>): no se pinta.</summary>
    public bool Hidden { get; init; }
}

/// <summary>Un grupo de campos. En una ficha se edita; en una lista muestra la fila seleccionada, de solo lectura.</summary>
public sealed record GroupElement(string Name, PageGroupLayout Group) : PageElement(Name);

/// <summary>Una subpágina (<see cref="ListPartPage{TEntity}"/> o <see cref="FactBoxPage{TEntity}"/>) enlazada con la página.</summary>
public sealed record PartElement(string Name, PagePartLayout Part) : PageElement(Name);

/// <summary>La tabla principal de una lista (sus columnas son <see cref="PageLayout.Columns"/>); una por página.</summary>
public sealed record RepeaterElement(string Name) : PageElement(Name);

/// <summary>Un campo suelto que una extensión añade dentro de un grupo; fuera de un grupo es un error (<c>DF0024</c>).</summary>
public sealed record FieldElement(string Name, PageFieldLayout Field) : PageElement(Name);

/// <summary>Una fila con una rejilla de 12 columnas: cada hijo ocupa su <see cref="PageElement.Span"/>.</summary>
public sealed record RowElement(string Name, IReadOnlyList<PageElement> Children) : PageElement(Name);

/// <summary>Unas pestañas; cada una (<see cref="TabElement"/>) contiene elementos.</summary>
public sealed record TabsElement(string Name, IReadOnlyList<TabElement> Tabs) : PageElement(Name);

/// <summary>Una pestaña de <see cref="TabsElement"/>: su título y sus elementos.</summary>
public sealed record TabElement(string Name, string Caption, IReadOnlyList<PageElement> Children) : PageElement(Name);

/// <summary>Algo que el constructor convierte en un elemento al terminar <c>Build</c> (las opciones se ponen después de añadirlo).</summary>
internal interface IElementSource
{
    PageElement ToElement();
}

/// <summary>
/// Los elementos de una zona, una fila o una pestaña, en el orden en que se declaran. Lo usan las páginas
/// (<c>page.Content(c =&gt; …)</c>, <c>page.Start(…)</c>, <c>page.End(…)</c>) y las extensiones de página
/// (<c>page.AddAfter("General", c =&gt; …)</c>).
/// </summary>
public sealed class ElementsBuilder<TEntity> where TEntity : TableEntity
{
    private readonly List<IElementSource> _items = [];

    internal ElementsBuilder() { }

    internal int Count => _items.Count;

    internal void Insert(int index, IElementSource item) => _items.Insert(index, item);

    internal void Add(IElementSource item) => _items.Add(item);

    /// <summary>Un grupo de campos. Su nombre es el caption, salvo que se le dé otro con <see cref="GroupBuilder{TEntity}.Name"/>.</summary>
    public GroupBuilder<TEntity> Group(string caption, Action<GroupBuilder<TEntity>> fields)
    {
        var group = new GroupBuilder<TEntity>(caption);
        fields(group);
        _items.Add(group);
        return group;
    }

    /// <summary>
    /// Una subpágina: una <see cref="ListPartPage{TEntity}"/> o una <see cref="FactBoxPage{TEntity}"/>, enlazada con
    /// <c>.Link(...)</c>. Su nombre es el de la clase de la página.
    /// </summary>
    public PartBuilder<TEntity> Part<TPart>() where TPart : PageDefinition
    {
        var part = new PartBuilder<TEntity>(typeof(TPart), PartArea.Content);
        _items.Add(part);
        return part;
    }

    /// <summary>La tabla principal de una lista, para colocarla entre otros elementos. Sin declararla, va la primera.</summary>
    public ElementBuilder<TEntity> Repeater(string name = PageZones.Repeater)
    {
        var element = new ElementBuilder<TEntity>(name, _ => new RepeaterElement(name));
        _items.Add(element);
        return element;
    }

    /// <summary>Una fila con columnas: cada elemento de dentro ocupa su <c>.Span(n)</c> de 12 (en pantallas estrechas, todo el ancho).</summary>
    public ElementBuilder<TEntity> Row(string name, Action<ElementsBuilder<TEntity>> children)
    {
        var inner = new ElementsBuilder<TEntity>();
        children(inner);
        var element = new ElementBuilder<TEntity>(name, n => new RowElement(n, inner.ToElements()));
        _items.Add(element);
        return element;
    }

    /// <summary>Unas pestañas: <c>c.Tabs("Detail", t =&gt; { t.Tab("Sales", s =&gt; …); t.Tab("Service", s =&gt; …); })</c>.</summary>
    public ElementBuilder<TEntity> Tabs(string name, Action<TabsBuilder<TEntity>> tabs)
    {
        var inner = new TabsBuilder<TEntity>();
        tabs(inner);
        var element = new ElementBuilder<TEntity>(name, n => new TabsElement(n, inner.ToTabs()));
        _items.Add(element);
        return element;
    }

    /// <summary>
    /// Una pestaña más, en una extensión que la añade a unas pestañas que ya existen
    /// (<c>page.AddLast("Detail", c =&gt; c.Tab("Fleet", t =&gt; …))</c>). Fuera de unas pestañas es <c>DF0024</c>.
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
    /// Un campo, en una extensión que lo coloca dentro de un grupo (<c>page.AddFirst("General", c =&gt; c.Field(x =&gt; x.Email))</c>)
    /// o junto a otro campo. Fuera de un grupo es <c>DF0024</c>.
    /// </summary>
    public FieldBuilder Field<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var field = new FieldBuilder(ExpressionHelper.Property(selector));
        _items.Add(new FieldSource(field));
        return field;
    }

    /// <summary>Un campo de una extensión de tabla (<c>c.Field&lt;CustomerFleet&gt;(f =&gt; f.FleetManager)</c>).</summary>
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

/// <summary>Las pestañas de un <see cref="ElementsBuilder{TEntity}.Tabs"/>.</summary>
public sealed class TabsBuilder<TEntity> where TEntity : TableEntity
{
    private readonly List<ElementBuilder<TEntity>> _tabs = [];

    internal TabsBuilder() { }

    /// <summary>Una pestaña con sus elementos; su nombre es el caption, salvo <c>.Name("…")</c>.</summary>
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

/// <summary>Las opciones comunes de una fila, unas pestañas, una pestaña o la tabla principal.</summary>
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

    /// <summary>Otro nombre (el ancla de las extensiones y la clave de la personalización).</summary>
    public ElementBuilder<TEntity> Name(string name) { _name = name; _explicitName = true; return this; }

    /// <summary>Columnas que ocupa dentro de una fila, de 1 a 12.</summary>
    public ElementBuilder<TEntity> Span(int columns) { _span = columns; return this; }

    PageElement IElementSource.ToElement() => ToElement();

    internal PageElement ToElement() => _create(_name) with { Span = _span, ExplicitName = _explicitName };
}

/// <summary>
/// La base de los constructores de páginas (25/11/2026): el contenido y los dos paneles laterales como árboles de elementos
/// con nombre. <see cref="ListBuilder{TEntity}"/> y <see cref="CardBuilder{TEntity}"/> derivan de él y añaden lo suyo
/// (columnas, paginación, vistas; grupos y layout de ficha).
/// </summary>
public abstract class PageBuilder<TEntity> where TEntity : TableEntity
{
    private protected readonly ElementsBuilder<TEntity> ContentElements = new();
    private protected readonly ElementsBuilder<TEntity> StartElements = new();
    private protected readonly ElementsBuilder<TEntity> EndElements = new();

    private protected PageBuilder() { }

    /// <summary>Elementos del contenido, en el centro de la página, detrás de los ya declarados.</summary>
    public PageBuilder<TEntity> Content(Action<ElementsBuilder<TEntity>> elements) { elements(ContentElements); return this; }

    /// <summary>Elementos del panel lateral izquierdo, plegable: subpáginas (FactBoxes y ListParts).</summary>
    public PageBuilder<TEntity> Start(Action<ElementsBuilder<TEntity>> elements) { elements(StartElements); return this; }

    /// <summary>Elementos del panel lateral derecho, plegable (los FactBoxes): subpáginas.</summary>
    public PageBuilder<TEntity> End(Action<ElementsBuilder<TEntity>> elements) { elements(EndElements); return this; }

    /// <summary>Pone en <paramref name="layout"/> el árbol declarado y deriva de él los grupos y las subpáginas.</summary>
    private protected PageLayout WithElements(PageLayout layout, IReadOnlyList<PageElement> content) =>
        PageLayoutTree.Normalize(layout with { Content = content, Start = StartElements.ToElements(), End = EndElements.ToElements() });
}

/// <summary>Lo que <c>Modify</c> cambia de un elemento ya colocado (de la página o de otra extensión).</summary>
public sealed class ElementModifier
{
    internal string? CaptionValue { get; private set; }
    internal bool? VisibleValue { get; private set; }
    internal bool? CollapsedValue { get; private set; }
    internal int? SpanValue { get; private set; }

    internal ElementModifier() { }

    /// <summary>Otro título (de un grupo, una subpágina, una pestaña o un campo).</summary>
    public ElementModifier Caption(string caption) { CaptionValue = caption; return this; }

    /// <summary>Lo muestra o lo oculta; oculto no se pinta, pero sigue siendo un ancla.</summary>
    public ElementModifier Visible(bool visible) { VisibleValue = visible; return this; }

    /// <summary>Un grupo que empieza plegado (o desplegado).</summary>
    public ElementModifier Collapsed(bool collapsed = true) { CollapsedValue = collapsed; return this; }

    /// <summary>Las columnas que ocupa dentro de su fila.</summary>
    public ElementModifier Span(int columns) { SpanValue = columns; return this; }

    internal ElementModification ToLayout(string name) => new(name, CaptionValue, VisibleValue, CollapsedValue, SpanValue);
}

/// <summary>Un cambio de <c>Modify</c> sobre el elemento <paramref name="Name"/>.</summary>
public sealed record ElementModification(string Name, string? Caption, bool? Visible, bool? Collapsed, int? Span);

/// <summary>Dónde coloca una extensión sus elementos respecto del ancla.</summary>
public enum ElementPosition
{
    /// <summary>Detrás del elemento, en su mismo contenedor.</summary>
    After,
    /// <summary>Delante del elemento, en su mismo contenedor.</summary>
    Before,
    /// <summary>Al principio del contenedor (una zona, un grupo, una fila o una pestaña).</summary>
    First,
    /// <summary>Al final del contenedor.</summary>
    Last,
}

/// <summary>Elementos que una extensión coloca junto al ancla <paramref name="Anchor"/>.</summary>
public sealed record PlacedElements(string Anchor, ElementPosition Position, IReadOnlyList<PageElement> Elements);

/// <summary>
/// Ayudas sobre el árbol de una página: completar uno antiguo y derivar de él <see cref="PageLayout.Groups"/> y
/// <see cref="PageLayout.Parts"/>, que siguen siendo lo que leen la API, los informes y la personalización.
/// </summary>
public static class PageLayoutTree
{
    /// <summary>
    /// Si la disposición no trae árbol (un FactBox, un diagrama, un calendario), lo construye con sus grupos y subpáginas: los
    /// grupos y las subpáginas del contenido, por ese orden, y los FactBoxes en el panel derecho. Después vuelve a derivar
    /// los grupos y las subpáginas del árbol, cada subpágina con el área de la zona donde está.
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

    /// <summary>Todos los elementos del árbol, en profundidad y en orden (los de una fila o pestaña detrás de ella).</summary>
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

    /// <summary>Todos los elementos de las tres zonas.</summary>
    public static IEnumerable<PageElement> All(PageLayout layout) => Flatten(layout.Content).Concat(Flatten(layout.Start)).Concat(Flatten(layout.End));

    /// <summary>Los hijos de un contenedor, o null si el elemento no contiene otros.</summary>
    public static IReadOnlyList<PageElement>? Children(PageElement element) => element switch
    {
        RowElement row => row.Children,
        TabsElement tabs => tabs.Tabs,
        TabElement tab => tab.Children,
        _ => null,
    };

    /// <summary>El mismo contenedor con otros hijos.</summary>
    public static PageElement WithChildren(PageElement element, IReadOnlyList<PageElement> children) => element switch
    {
        RowElement row => row with { Children = children },
        TabsElement tabs => tabs with { Tabs = [.. children.OfType<TabElement>()] },
        TabElement tab => tab with { Children = children },
        _ => element,
    };

    // Cada subpágina lleva el área de su zona (un FactBox del panel izquierdo es Start), y así lo ven PageParts y la API.
    private static IReadOnlyList<PageElement> Areas(IReadOnlyList<PageElement> elements, PartArea area) =>
        [.. elements.Select(e => e switch
        {
            PartElement part => part with { Part = part.Part with { Area = area } },
            _ when Children(e) is { } children => WithChildren(e, Areas(children, area)),
            _ => e,
        })];
}
