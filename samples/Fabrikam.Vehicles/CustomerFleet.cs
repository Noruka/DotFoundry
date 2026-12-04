using System.ComponentModel.DataAnnotations;
using Acme.Customers;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Fabrikam.Vehicles;

/// <summary>
/// Una extensión de tabla: añade campos a <c>Customer</c>, que es de OTRA extensión,
/// sin tocarla. Los campos viven en una tabla compañera del esquema de Fabrikam (<c>fabrikam_vehicles.customer</c>,
/// una fila por cliente, enlazada por <c>SystemId</c>); el código los lee y escribe con <c>customer.Extension&lt;CustomerFleet&gt;()</c>
/// y las páginas los colocan con una <see cref="DotFoundry.Pages.PageExtension{TEntity}"/>.
/// </summary>
[ExtendsTable(typeof(Customer))]
public class CustomerFleet : TableExtension<Customer>
{
    [Field("fleet_discount"), Caption("Fleet Discount %")]
    public decimal FleetDiscount { get; set; }

    [MaxLength(60)]
    [Field("fleet_manager"), Caption("Fleet Manager")]
    public string? FleetManager { get; set; }

    [Field("preferred_fuel"), Caption("Preferred Fuel")]
    public FuelType? PreferredFuel { get; set; }

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(FleetDiscount) && FleetDiscount is < 0 or > 50)
            throw new FieldValidationException(nameof(FleetDiscount), T("The fleet discount is between 0 and 50 %."));
    }
}
