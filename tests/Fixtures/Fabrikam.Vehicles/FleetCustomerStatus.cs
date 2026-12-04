using Acme.Customers;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Fabrikam.Vehicles;

/// <summary>
/// Values Fabrikam adds to Acme's customer status. The ordinal is what is stored: it cannot repeat another value of the
/// enum (DF0171). Without <c>[Implementation]</c>, the invoicing policy is the <c>Default</c> Acme declares; here it
/// specifies its own.
/// </summary>
[ExtendsEnum(typeof(CustomerStatus))]
public static class FleetCustomerStatus
{
    /// <summary>The customer's fleet is under review: no invoicing until it ends.</summary>
    [Caption("Fleet review"), Style(FieldStyle.Ambiguous), Implementation(typeof(InvoicingBlocked))]
    public static readonly CustomerStatus FleetReview = CustomerStatus.Value(50000);
}
