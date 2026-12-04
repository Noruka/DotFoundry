using Acme.Customers;
using DotFoundry.Pages;

namespace Fabrikam.Vehicles;

/// <summary>
/// A page extension with layout: adds to (Acme's) customer card a group with the table extension's fields and places
/// one of them after a field of the card itself.
/// </summary>
[ExtendsPage(typeof(CustomerCard))]
public class CustomerCardFleet : PageExtension<Customer>
{
    protected override void Build(PageExtensionBuilder<Customer> page)
    {
        page.AddField<CustomerFleet>(f => f.FleetManager).After<Customer>(c => c.Email);
        page.AddGroup("Fleet", g =>
        {
            g.Field<CustomerFleet>(f => f.FleetDiscount).Format("N2");
            g.Field<CustomerFleet>(f => f.PreferredFuel);
        });
    }

    /// <summary>Actions can live in the same class: this one opens the vehicle list from the customer card.</summary>
    [PageAction("Vehicles", Icon = "car", Area = ActionArea.Related)]
    public void OpenVehicles(ActionContext<Customer> context) => context.Open<VehicleList>();
}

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
