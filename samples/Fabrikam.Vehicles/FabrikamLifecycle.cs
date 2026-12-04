using Acme.Customers;
using DotFoundry.Extensions;

namespace Fabrikam.Vehicles;

/// <summary>
/// La instalación y la actualización de la extensión. La
/// plataforma las ejecuta al instalar el paquete en un entorno (una vez, y una vez por empresa, también para las empresas
/// que se creen después) y al instalar una versión mayor que la registrada. Cada método corre en su propia transacción.
/// </summary>
public sealed class FabrikamLifecycle : ExtensionLifecycle
{
    /// <summary>Datos de partida por empresa: un vehículo de demostración si la empresa no tiene ninguno.</summary>
    public override async Task OnInstallPerCompanyAsync(LifecycleContext context)
    {
        if (context.Data.Query<Vehicle>().Any()) return;
        context.Data.Add(new Vehicle { Plate = "DEMO-001", Model = "Demo Van", Fuel = FuelType.Diesel, Seats = 3, InServiceSince = new DateOnly(2026, 1, 1), Mileage = 1200 });
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }

    /// <summary>Una migración de datos con etiqueta, para que no se repita aunque la actualización se reintente.</summary>
    public override async Task OnUpgradePerCompanyAsync(UpgradeContext context)
    {
        const string tag = "FLEET-DEFAULT-DISCOUNT-2026-10";
        if (await context.HasTagAsync(tag)) return;
        foreach (var customer in context.Data.Query<Customer>().Where(c => c.Kind == CustomerKind.Company).ToList())
        {
            await context.Data.LoadExtensionsAsync(customer, context.CancellationToken);
            var fleet = customer.Extension<CustomerFleet>();
            if (fleet.FleetDiscount == 0) fleet.FleetDiscount = 5;
        }
        await context.Data.SaveChangesAsync(context.CancellationToken);
        await context.SetTagAsync(tag);
    }
}
