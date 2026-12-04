using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Fabrikam.Vehicles;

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
