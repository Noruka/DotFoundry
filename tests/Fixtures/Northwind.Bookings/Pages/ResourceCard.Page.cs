using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Bookings;

[Page, Caption("Resource Card")]
public class ResourceCard : CardPage<Resource>
{
    protected override void Build(CardBuilder<Resource> card)
    {
        card.Group("General", g =>
        {
            g.Field(r => r.Code);
            g.Field(r => r.Name);
            g.Field(r => r.Kind).Control(FieldControl.ToggleGroup);
            g.Field(r => r.Capacity).Control(FieldControl.Stepper).Range(1, 500);
            g.Field(r => r.Color).Control(FieldControl.Color);
            g.Field(r => r.Active).Control(FieldControl.Switch);
        });
        card.Group("Opening hours", g =>
        {
            g.Field(r => r.OpensAt);
            g.Field(r => r.ClosesAt);
            g.Field(r => r.WorkingDays).FullWidth();
        });
        card.Group("Photo", g =>
        {
            g.Collapsed();
            g.Field(r => r.Photo).Control(FieldControl.Image);
        });
        card.Part<ResourceServicesPart>().Caption("Services offered").Link<ResourceService>(s => s.ResourceCode, r => r.Code);
        card.Part<ResourceBookingsPart>().Caption("Bookings").Link<Booking>(b => b.ResourceCode, r => r.Code);
    }
}
