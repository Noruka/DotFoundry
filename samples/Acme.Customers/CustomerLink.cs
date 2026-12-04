using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Acme.Customers;

/// <summary>Tipo de relación entre dos clientes; cada valor lleva el estilo con el que se pinta como insignia.</summary>
public enum CustomerLinkKind
{
    [Caption("Partner"), Style(FieldStyle.StandardAccent)] Partner,
    [Caption("Supplier"), Style(FieldStyle.Ambiguous)] Supplier,
    [Caption("Subsidiary"), Style(FieldStyle.Favorable)] Subsidiary,
    [Caption("Competitor"), Style(FieldStyle.Unfavorable)] Competitor,
}

/// <summary>
/// Una relación entre dos clientes: la tabla de enlaces de la muestra de diagramas (10/10/2026). Cada fila es una flecha
/// de <see cref="FromNo"/> a <see cref="ToNo"/> en <see cref="CustomerNetworkDiagram"/>; los dos campos llevan
/// <see cref="TableRelationAttribute"/>, así que son claves foráneas y la ficha los elige con un desplegable.
/// </summary>
[Table("customer_link"), Caption("Customer Link")]
public class CustomerLink : TableEntity
{
    [MaxLength(20)]
    [Field("from_no"), Caption("From Customer")]
    [TableRelation(typeof(Customer), DisplayField = nameof(Customer.Name), OnDelete = RelationDelete.Cascade)]
    public string FromNo { get; set; } = string.Empty;

    [MaxLength(20)]
    [Field("to_no"), Caption("To Customer")]
    [TableRelation(typeof(Customer), DisplayField = nameof(Customer.Name), OnDelete = RelationDelete.Cascade)]
    public string ToNo { get; set; } = string.Empty;

    [Field("kind"), Caption("Kind")]
    public CustomerLinkKind Kind { get; set; } = CustomerLinkKind.Partner;

    [MaxLength(100)]
    [Field("description"), Caption("Description")]
    public string? Description { get; set; }

    public override void OnInsert()
    {
        TestField(FromNo, nameof(FromNo));
        TestField(ToNo, nameof(ToNo));
        if (FromNo == ToNo)
            throw new PlatformException(T("A customer cannot be linked to itself."));
    }

    public override void OnModify()
    {
        if (FromNo == ToNo)
            throw new PlatformException(T("A customer cannot be linked to itself."));
    }
}

/// <summary>Las relaciones como lista normal, para verlas y editarlas en tabla.</summary>
[Page(UsageCategory.Lists), Caption("Customer Links")]
public class CustomerLinkList : ListPage<CustomerLink>
{
    protected override void Build(ListBuilder<CustomerLink> list)
    {
        list.Column(l => l.FromNo).Width(160);
        list.Column(l => l.ToNo).Width(160);
        list.Column(l => l.Kind).Control(FieldControl.Badge).Width(120);
        list.Column(l => l.Description);
        list.CardPage<CustomerLinkCard>();
        list.OrderBy(l => l.FromNo);
        list.Paging(PagingMode.Pages, 20);
    }
}

[Page, Caption("Customer Link Card")]
public class CustomerLinkCard : CardPage<CustomerLink>
{
    protected override void Build(CardBuilder<CustomerLink> card)
    {
        card.Group("General", g =>
        {
            g.Field(l => l.FromNo);          // lookup con búsqueda sobre los clientes
            g.Field(l => l.ToNo);
            g.Field(l => l.Kind).Control(FieldControl.ToggleGroup);
            g.Field(l => l.Description).FullWidth();
        });
    }
}

/// <summary>
/// La red de clientes como diagrama (Shiruka, 10/10/2026): cada cliente es un nodo con su número y su estado, y cada fila
/// de <see cref="CustomerLink"/> una flecha con el tipo de relación como etiqueta y color. Doble clic abre la ficha del cliente;
/// arrastrar desde el asa de un nodo seleccionado a otro crea un enlace (<c>Editable</c>) y Suprimir lo borra. Las
/// posiciones se guardan por empresa; «Arrange» las olvida y vuelve a colocar los nodos en capas siguiendo las flechas.
/// </summary>
[Page(UsageCategory.Lists), Caption("Customer Network")]
public class CustomerNetworkDiagram : DiagramPage<Customer>
{
    protected override void Build(DiagramBuilder<Customer> diagram)
    {
        // Qué muestra cada nodo: título, subtítulo, insignia de cabecera y campos; el estado da el color de la franja y del icono.
        diagram.Title(c => c.Name);
        diagram.Subtitle(c => c.No);
        diagram.Icon("building-2");
        diagram.Badge(c => c.Status);
        diagram.Accent(c => c.Status);
        diagram.Field(c => c.Kind);
        diagram.Field(c => c.Balance).Format("N2");
        diagram.NodeSize(DiagramNodeSize.Medium);
        diagram.NodeShape(DiagramNodeShape.Card);
        // Las flechas: una por fila de enlace, con el tipo como etiqueta y como color, en ángulo recto y con punta en el destino.
        diagram.Links<CustomerLink>(l => l.FromNo, l => l.ToNo)
            .Label<CustomerLink, CustomerLinkKind>(l => l.Kind)
            .Style<CustomerLink, CustomerLinkKind>(l => l.Kind)
            .Line(DiagramLine.Orthogonal)
            .Arrows(DiagramArrows.Forward)
            .Width(2)
            .CardPage<CustomerLinkCard>();
        diagram.CardPage<CustomerCard>();
        diagram.OrderBy(c => c.No);
        // Colocación: en capas de izquierda a derecha, con aire entre nodos y entre capas, encuadrado al abrir.
        diagram.Arrangement(DiagramArrangement.Layered);
        diagram.Direction(DiagramDirection.LeftToRight);
        diagram.Spacing(betweenNodes: 56, betweenLayers: 160);
        diagram.Margin(64);
        diagram.Zoom(DiagramZoom.Fit, min: 0.2, max: 2);
        diagram.MaxNodes(100);
        // Qué puede hacer el usuario: mover nodos (se guarda), seleccionar varios, crear y borrar enlaces.
        diagram.Movable();
        diagram.MultiSelect();
        diagram.Editable(create: true, delete: true);
        diagram.FactBox<CustomerDetailsFactBox>();
    }

    /// <summary>Una acción sobre los nodos seleccionados, como en una lista.</summary>
    [PageAction("Contacted today", Icon = "phone", Promoted = true, Permission = "Modify")]
    public void ContactedToday(IQueryable<Customer> selected, ActionContext<Customer> context)
    {
        var count = 0;
        foreach (var customer in selected)
        {
            customer.LastContactAt = DateTimeOffset.UtcNow;
            count++;
        }
        context.Message(count == 0 ? T("Select a customer in the diagram first.") : T("{0} customer(s) marked as contacted today.", count));
    }

    [PageAction("All links", Icon = "rows-3", Area = ActionArea.Navigation)]
    public void OpenLinks(ActionContext<Customer> context) => context.Open<CustomerLinkList>();
}
