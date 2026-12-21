using System.ComponentModel.DataAnnotations;
using Acme.Customers;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Fabrikam.Vehicles;

/// <summary>
/// A table extension: adds fields to <c>Customer</c>, which belongs to ANOTHER extension, without touching it. The
/// fields live in a companion table in Fabrikam's schema (<c>fabrikam_vehicles.customer</c>, one row per customer,
/// linked by <c>SystemId</c>); code reads and writes them with <c>customer.Extension&lt;CustomerFleet&gt;()</c> and
/// pages place them with a <see cref="DotFoundry.Pages.PageExtension{TEntity}"/>.
/// </summary>
[ExtendsTable<Customer>]
public class CustomerFleet : TableExtension<Customer>, IValidations<CustomerFleet>
{
    [Field("fleet_discount"), Caption("Fleet Discount %")]
    public decimal FleetDiscount { get; set; }

    [MaxLength(60)]
    [Field("fleet_manager"), Caption("Fleet Manager")]
    public string? FleetManager { get; set; }

    [Field("preferred_fuel"), Caption("Preferred Fuel")]
    public FuelType? PreferredFuel { get; set; }

    public static void Validations(ValidationBuilder<CustomerFleet> v)
    {
        v.RuleFor(x => x.FleetDiscount).InclusiveBetween(0, 50).WithMessage(T("The fleet discount is between 0 and 50 %."));
    }
}
