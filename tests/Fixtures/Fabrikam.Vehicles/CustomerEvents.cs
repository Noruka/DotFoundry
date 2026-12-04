using Acme.Customers;
using DotFoundry.Events;
using DotFoundry.Pages;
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

/// <summary>
/// An integration event: published by whoever retires a vehicle and handled by anyone, in the same transaction.
/// </summary>
public sealed record VehicleRetired(string Plate, string? CustomerNo, decimal Mileage) : IIntegrationEvent;

/// <summary>A listener for <see cref="VehicleRetired"/>; here the extension itself, but it could be another.</summary>
public class VehicleRetiredHandler
{
    [EventSubscriber]
    public void OnRetired(VehicleRetired retired, IDataContext data)
    {
        if (retired.CustomerNo is null) return;
        var customer = data.Query<Customer>().FirstOrDefault(c => c.No == retired.CustomerNo);
        if (customer is null) return;
        customer.LastContactAt = DateTimeOffset.UtcNow;
    }
}
