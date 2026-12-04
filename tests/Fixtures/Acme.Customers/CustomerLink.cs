using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Acme.Customers;

/// <summary>
/// Type of relationship between two customers; each value carries the style used to render it as a badge.
/// </summary>
public enum CustomerLinkKind
{
    [Caption("Partner"), Style(FieldStyle.StandardAccent)] Partner,
    [Caption("Supplier"), Style(FieldStyle.Ambiguous)] Supplier,
    [Caption("Subsidiary"), Style(FieldStyle.Favorable)] Subsidiary,
    [Caption("Competitor"), Style(FieldStyle.Unfavorable)] Competitor,
}

/// <summary>
/// A relationship between two customers: the links table of the diagram sample. Each row is an arrow from
/// <see cref="FromNo"/> to <see cref="ToNo"/> in <see cref="CustomerNetworkDiagram"/>; both fields have
/// <see cref="TableRelationAttribute"/>, so they are foreign keys and the card picks them from a drop-down.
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

/// <summary>The relationships as a plain list, to view and edit them in a grid.</summary>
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
            g.Field(l => l.FromNo);          // lookup with search over customers
            g.Field(l => l.ToNo);
            g.Field(l => l.Kind).Control(FieldControl.ToggleGroup);
            g.Field(l => l.Description).FullWidth();
        });
    }
}

/// <summary>
/// The customer network as a diagram: each customer is a node with its number and status, and each
/// <see cref="CustomerLink"/> row is an arrow labeled and colored by relationship type. Double-click opens the customer
/// card; dragging from a selected node's handle to another creates a link (<c>Editable</c>) and Delete removes it.
/// Positions are stored per company; "Arrange" forgets them and lays out the nodes in layers following the arrows.
/// </summary>
[Page(UsageCategory.Lists), Caption("Customer Network")]
public class CustomerNetworkDiagram : DiagramPage<Customer>
{
    protected override void Build(DiagramBuilder<Customer> diagram)
    {
        // What each node shows: title, subtitle, header badge and fields; the status sets the stripe and icon color.
        diagram.Title(c => c.Name);
        diagram.Subtitle(c => c.No);
        diagram.Icon("building-2");
        diagram.Badge(c => c.Status);
        diagram.Accent(c => c.Status);
        diagram.Field(c => c.Kind);
        diagram.Field(c => c.Balance).Format("N2");
        diagram.NodeSize(DiagramNodeSize.Medium);
        diagram.NodeShape(DiagramNodeShape.Card);
        // Arrows: one per link row, with the type as label and color, right-angled and with the tip at the target.
        diagram.Links<CustomerLink>(l => l.FromNo, l => l.ToNo)
            .Label<CustomerLink, CustomerLinkKind>(l => l.Kind)
            .Style<CustomerLink, CustomerLinkKind>(l => l.Kind)
            .Line(DiagramLine.Orthogonal)
            .Arrows(DiagramArrows.Forward)
            .Width(2)
            .CardPage<CustomerLinkCard>();
        diagram.CardPage<CustomerCard>();
        diagram.OrderBy(c => c.No);
        // Placement: layers from left to right, with space between nodes and layers, fitted on open.
        diagram.Arrangement(DiagramArrangement.Layered);
        diagram.Direction(DiagramDirection.LeftToRight);
        diagram.Spacing(betweenNodes: 56, betweenLayers: 160);
        diagram.Margin(64);
        diagram.Zoom(DiagramZoom.Fit, min: 0.2, max: 2);
        diagram.MaxNodes(100);
        // What the user can do: move nodes (saved), select several, create and delete links.
        diagram.Movable();
        diagram.MultiSelect();
        diagram.Editable(create: true, delete: true);
        diagram.FactBox<CustomerDetailsFactBox>();
    }

    /// <summary>An action on the selected nodes, as in a list.</summary>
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
