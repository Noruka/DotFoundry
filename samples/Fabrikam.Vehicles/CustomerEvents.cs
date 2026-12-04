using Acme.Customers;
using DotFoundry.Events;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Fabrikam.Vehicles;

/// <summary>
/// Suscriptores de eventos de tabla de OTRA extensión:
/// corren dentro de la transacción del que guarda, con los mismos servicios que una acción. Si uno lanza, se
/// revierte todo y el error llega al usuario que guardaba el cliente.
/// </summary>
public class CustomerEvents
{
    /// <summary>Un cliente con vehículos no se borra (como un <c>OnBeforeDeleteEvent</c> que lanza Error).</summary>
    [EventSubscriber(typeof(Customer), TableEvent.OnBeforeDelete)]
    public void PreventDeleteWithVehicles(Customer customer, IDataContext data)
    {
        if (data.Query<Vehicle>().Any(v => v.CustomerNo == customer.No))
            throw new PlatformException(T("Customer {0} still has vehicles; reassign them before deleting it.", customer.No));
    }

    /// <summary>Al bloquear un cliente se desvinculan sus vehículos; el cambio va en la misma transacción.</summary>
    [EventSubscriber(typeof(Customer), TableEvent.OnBeforeModify)]
    public void ReleaseVehiclesWhenBlocked(Customer customer, IDataContext data)
    {
        if (!customer.Blocked) return;
        foreach (var vehicle in data.Query<Vehicle>().Where(v => v.CustomerNo == customer.No))
            vehicle.CustomerNo = null;
    }

    /// <summary>Por campo, al aceptar un valor en la ficha (<c>OnAfterValidateEvent</c>): un descuento alto exige gestor de flota.</summary>
    [EventSubscriber(typeof(Customer), TableEvent.OnAfterValidate, Field = nameof(CustomerFleet.FleetDiscount))]
    public void RequireManagerForBigDiscounts(Customer customer)
    {
        var fleet = customer.Extension<CustomerFleet>();
        if (fleet.FleetDiscount > 20 && string.IsNullOrWhiteSpace(fleet.FleetManager))
            throw new FieldValidationException(nameof(CustomerFleet.FleetDiscount), T("Discounts above 20 % need a fleet manager."));
    }
}

/// <summary>
/// Un suscriptor de una acción de página de OTRA extensión (03/12/2026): corre antes de «Toggle blocked» de la ficha de
/// cliente de Acme, en su misma transacción, y recibe lo mismo que la acción. Podría rechazarla lanzando o sustituirla
/// poniendo <see cref="HandledEvent.Handled"/>; aquí solo avisa de lo que hará <see cref="CustomerEvents.ReleaseVehiclesWhenBlocked"/>.
/// </summary>
public class CustomerCardActions
{
    [EventSubscriber(typeof(CustomerCard), nameof(CustomerCard.ToggleBlocked), ActionEvent.OnBefore)]
    public void WarnAboutVehicles(Customer customer, ActionContext<Customer> context, IDataContext data)
    {
        if (customer.Blocked) return;   // la acción va a desbloquearlo
        var vehicles = data.Query<Vehicle>().Count(v => v.CustomerNo == customer.No);
        if (vehicles > 0) context.Message(T("{0} vehicle(s) of {1} will be released.", vehicles, customer.Name));
    }
}

/// <summary>Un evento de integración: lo publica quien retira un vehículo y lo escucha quien quiera, en la misma transacción.</summary>
public sealed record VehicleRetired(string Plate, string? CustomerNo, decimal Mileage) : IIntegrationEvent;

/// <summary>Quien escucha <see cref="VehicleRetired"/>; aquí la propia extensión, pero podría ser otra.</summary>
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
