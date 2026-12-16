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
    [PageAction("Vehicles", Icon = Icon.Car, Area = ActionArea.Related)]
    public void OpenVehicles(ActionContext<Customer> context) => context.Open<VehicleList>();
}
