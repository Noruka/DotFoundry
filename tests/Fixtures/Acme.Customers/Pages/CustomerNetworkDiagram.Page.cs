using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Acme.Customers;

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
        diagram.Icon(Icon.Building2);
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
    [PageAction("Contacted today", Icon = Icon.Phone, Promoted = true, Permission = "Modify")]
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

    [PageAction("All links", Icon = Icon.Rows3, Area = ActionArea.Navigation)]
    public void OpenLinks(ActionContext<Customer> context) => context.Open<CustomerLinkList>();
}
