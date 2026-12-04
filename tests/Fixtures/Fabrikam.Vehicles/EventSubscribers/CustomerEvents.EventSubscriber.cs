using Acme.Customers;
using DotFoundry.Events;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Fabrikam.Vehicles;

/// <summary>
/// Table event subscribers on ANOTHER extension's table: they run inside the saving transaction, with the same
/// services as an action. If one throws, everything rolls back and the error reaches the user saving the customer.
/// </summary>
public class CustomerEvents
{
    /// <summary>
    /// A customer with vehicles cannot be deleted (an <c>OnBeforeDeleteEvent</c> that throws an error).
    /// </summary>
    [EventSubscriber(typeof(Customer), TableEvent.OnBeforeDelete)]
    public void PreventDeleteWithVehicles(Customer customer, IDataContext data)
    {
        if (data.Query<Vehicle>().Any(v => v.CustomerNo == customer.No))
            throw new PlatformException(T("Customer {0} still has vehicles; reassign them before deleting it.", customer.No));
    }

    /// <summary>Blocking a customer unlinks its vehicles; the change goes in the same transaction.</summary>
    [EventSubscriber(typeof(Customer), TableEvent.OnBeforeModify)]
    public void ReleaseVehiclesWhenBlocked(Customer customer, IDataContext data)
    {
        if (!customer.Blocked) return;
        foreach (var vehicle in data.Query<Vehicle>().Where(v => v.CustomerNo == customer.No))
            vehicle.CustomerNo = null;
    }

    /// <summary>
    /// Per field, when a value is accepted on the card (<c>OnAfterValidateEvent</c>): a high discount requires a fleet
    /// manager.
    /// </summary>
    [EventSubscriber(typeof(Customer), TableEvent.OnAfterValidate, Field = nameof(CustomerFleet.FleetDiscount))]
    public void RequireManagerForBigDiscounts(Customer customer)
    {
        var fleet = customer.Extension<CustomerFleet>();
        if (fleet.FleetDiscount > 20 && string.IsNullOrWhiteSpace(fleet.FleetManager))
            throw new FieldValidationException(nameof(CustomerFleet.FleetDiscount), T("Discounts above 20 % need a fleet manager."));
    }
}
