using Acme.Customers;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Fabrikam.Vehicles;

/// <summary>
/// Valores que Fabrikam añade al estado de cliente de Acme. El ordinal es el que se guarda:
/// no puede repetir el de otro valor del enumerado (DF0171). Sin <c>[Implementation]</c>, la política de facturación es la
/// <c>Default</c> que declara Acme; aquí se indica la suya.
/// </summary>
[ExtendsEnum(typeof(CustomerStatus))]
public static class FleetCustomerStatus
{
    /// <summary>La flota del cliente está en revisión: no se le factura hasta que termine.</summary>
    [Caption("Fleet review"), Style(FieldStyle.Ambiguous), Implementation(typeof(InvoicingBlocked))]
    public static readonly CustomerStatus FleetReview = CustomerStatus.Value(50000);
}
