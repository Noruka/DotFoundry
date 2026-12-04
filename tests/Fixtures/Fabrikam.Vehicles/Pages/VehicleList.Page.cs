using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Fabrikam.Vehicles;

[Page(UsageCategory.Lists), Caption("Vehicles")]
public class VehicleList : ListPage<Vehicle>
{
    protected override void Build(ListBuilder<Vehicle> list)
    {
        list.Column(v => v.Plate).Width(120);
        list.Column(v => v.Model);
        list.Column(v => v.Fuel);
        list.Column(v => v.Seats);
        list.Column(v => v.Mileage).Format("N0");
        list.Column(v => v.CustomerName);
        list.CardPage<VehicleCard>();
        list.OrderBy(v => v.Plate);
    }
}
