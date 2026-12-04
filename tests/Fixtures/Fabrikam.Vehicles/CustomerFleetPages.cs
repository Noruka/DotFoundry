using Acme.Customers;
using DotFoundry.Pages;

namespace Fabrikam.Vehicles;

/// <summary>
/// Una extensión de página con disposición: añade a la ficha de cliente (de Acme) un grupo con los campos de la
/// extensión de tabla y coloca uno de ellos detrás de un campo de la propia ficha.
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

    /// <summary>Las acciones también pueden ir en la misma clase: esta abre la lista de vehículos desde la ficha de cliente.</summary>
    [PageAction("Vehicles", Icon = "car", Area = ActionArea.Related)]
    public void OpenVehicles(ActionContext<Customer> context) => context.Open<VehicleList>();
}

/// <summary>A la lista de clientes le añade una columna de la extensión de tabla y la ofrece en el panel de filtros.</summary>
[ExtendsPage(typeof(CustomerList))]
public class CustomerListFleet : PageExtension<Customer>
{
    protected override void Build(PageExtensionBuilder<Customer> page)
    {
        page.AddColumn<CustomerFleet>(f => f.FleetDiscount).After<Customer>(c => c.CreditLimit).Format("N2");
        page.AddFilterField<CustomerFleet>(f => f.FleetManager);
    }
}
