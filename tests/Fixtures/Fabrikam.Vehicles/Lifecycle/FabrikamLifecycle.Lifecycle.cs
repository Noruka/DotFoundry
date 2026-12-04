using Acme.Customers;
using DotFoundry.Extensions;

namespace Fabrikam.Vehicles;

/// <summary>
/// The extension's installation and upgrade. The platform runs them when the package is installed in an environment
/// (once, and once per company, including companies created later) and when a version higher than the registered one
/// is installed. Each method runs in its own transaction.
/// </summary>
public sealed class FabrikamLifecycle : ExtensionLifecycle
{
    /// <summary>Per-company seed data: a demo vehicle if the company has none.</summary>
    public override async Task OnInstallPerCompanyAsync(LifecycleContext context)
    {
        if (context.Data.Query<Vehicle>().Any()) return;
        context.Data.Add(new Vehicle { Plate = "DEMO-001", Model = "Demo Van", Fuel = FuelType.Diesel, Seats = 3, InServiceSince = new DateOnly(2026, 1, 1), Mileage = 1200 });
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }

    /// <summary>A tagged data migration, so it does not repeat even if the upgrade is retried.</summary>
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
