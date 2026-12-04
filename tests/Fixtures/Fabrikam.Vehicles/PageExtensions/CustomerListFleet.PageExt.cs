using Acme.Customers;
using DotFoundry.Pages;

namespace Fabrikam.Vehicles;

/// <summary>Adds a table extension column to the customer list and offers it in the filter pane.</summary>
[ExtendsPage(typeof(CustomerList))]
public class CustomerListFleet : PageExtension<Customer>
{
    protected override void Build(PageExtensionBuilder<Customer> page)
    {
        page.AddColumn<CustomerFleet>(f => f.FleetDiscount).After<Customer>(c => c.CreditLimit).Format("N2");
        page.AddFilterField<CustomerFleet>(f => f.FleetManager);
    }
}
