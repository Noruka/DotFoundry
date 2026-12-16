using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

[Caption("Sales")]
public class SalesLinks : LinksWidget
{
    protected override void Build(LinksBuilder links) => links
        .Icon(Icon.Briefcase)
        .Page<CustomerList>("Customers", Icon.Table, "Paged list")
        .Page<CustomerScrollList>("Customers (scroll)", Icon.Scroll, "Infinite scroll")
        .Page<CustomerCard>("New customer", Icon.UserPlus, "Create a customer");
}
