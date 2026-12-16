using DotFoundry.Pages;

namespace Fabrikam.Vehicles;

/// <summary>Actions added to a page from another class, here to the list itself.</summary>
[ExtendsPage(typeof(VehicleList))]
public class VehicleListActions
{
    [PageAction("Add 1,000 km", Icon = Icon.Gauge, Promoted = true)]
    public void AddMileage(IQueryable<Vehicle> selected)
    {
        foreach (var vehicle in selected)
            vehicle.Mileage += 1000;
    }
}
