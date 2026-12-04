using Acme.Customers;
using DotFoundry.Events;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Fabrikam.Vehicles;

/// <summary>
/// A subscriber to a page action of ANOTHER extension: runs before "Toggle blocked" on Acme's customer card, in the
/// same transaction, and receives the same input as the action. It could reject it by throwing or replace it by
/// setting <see cref="HandledEvent.Handled"/>; here it only announces what
/// <see cref="CustomerEvents.ReleaseVehiclesWhenBlocked"/> will do.
/// </summary>
public class CustomerCardActions
{
    [EventSubscriber(typeof(CustomerCard), nameof(CustomerCard.ToggleBlocked), ActionEvent.OnBefore)]
    public void WarnAboutVehicles(Customer customer, ActionContext<Customer> context, IDataContext data)
    {
        if (customer.Blocked) return;   // the action is about to unblock it
        var vehicles = data.Query<Vehicle>().Count(v => v.CustomerNo == customer.No);
        if (vehicles > 0) context.Message(T("{0} vehicle(s) of {1} will be released.", vehicles, customer.Name));
    }
}
