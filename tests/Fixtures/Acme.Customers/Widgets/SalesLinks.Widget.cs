using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

[Caption("Sales")]
public class SalesLinks : LinksWidget
{
    protected override void Build(LinksBuilder links) => links
        .Icon("briefcase")
        .Page<CustomerList>("Customers", "table", "Paged list")
        .Page<CustomerScrollList>("Customers (scroll)", "scroll", "Infinite scroll")
        .Page<CustomerCard>("New customer", "user-plus", "Create a customer");
}
