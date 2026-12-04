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

[Page, Caption("Vehicle Card")]
public class VehicleCard : CardPage<Vehicle>
{
    protected override void Build(CardBuilder<Vehicle> card)
    {
        card.Group("General", g =>
        {
            g.Field(v => v.Plate);
            g.Field(v => v.Model);
            g.Field(v => v.Fuel);
            g.Field(v => v.Seats);
        });
        card.Group("Service", g =>
        {
            g.Field(v => v.InServiceSince);
            g.Field(v => v.Mileage).Format("N0");
        });
        card.Group("Owner", g =>
        {
            g.Field(v => v.CustomerNo);
            g.Field(v => v.CustomerName);
        });
    }
}

/// <summary>Acciones añadidas a una página desde otra clase: aquí a la propia lista.</summary>
[ExtendsPage(typeof(VehicleList))]
public class VehicleListActions
{
    [PageAction("Add 1,000 km", Icon = "gauge", Promoted = true)]
    public void AddMileage(IQueryable<Vehicle> selected)
    {
        foreach (var vehicle in selected)
            vehicle.Mileage += 1000;
    }
}
