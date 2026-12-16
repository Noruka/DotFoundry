using DotFoundry.Events;
using DotFoundry.Pages;
using static DotFoundry.Globalization.Translations;

namespace Fabrikam.Vehicles;

/// <summary>
/// Actions that receive services: the extension's own and the platform's (<see cref="IEventPublisher"/>).
/// </summary>
[ExtendsPage(typeof(VehicleList))]
public class VehicleFleetActions
{
    [PageAction("Average mileage", Icon = Icon.Gauge, Area = ActionArea.Reports)]
    public void AverageMileage(ActionContext<Vehicle> context, IMileageService mileage)
        => context.Message(T("Average mileage: {0:N0} km.", mileage.Average(context.Data.Query<Vehicle>())));

    /// <summary>Retires the selected vehicles, publishing an integration event for each.</summary>
    [PageAction("Retire", Icon = Icon.Archive, Confirm = "Retire {count} vehicle(s)?", Destructive = true, Permission = "Delete")]
    public async Task Retire(IQueryable<Vehicle> selected, ActionContext<Vehicle> context, IEventPublisher events)
    {
        foreach (var vehicle in selected.ToList())
        {
            await events.PublishAsync(new VehicleRetired(vehicle.Plate, vehicle.CustomerNo, vehicle.Mileage), context.CancellationToken);
            context.Data.Remove(vehicle);
        }
    }
}
