using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Bookings;

[Page, Caption("Service Card")]
public class ServiceCard : CardPage<Service>
{
    protected override void Build(CardBuilder<Service> card)
    {
        card.Group("General", g =>
        {
            g.Field(s => s.Code);
            g.Field(s => s.Name);
            g.Field(s => s.DurationMinutes).Control(FieldControl.Slider).Range(5, 240, 5).Help("Minutes the resource is busy.");
            g.Field(s => s.BufferMinutes).Control(FieldControl.Stepper).Range(0, 120, 5).Help("Cleaning or preparation time after each booking.");
            g.Field(s => s.Price).Control(FieldControl.Currency);
            g.Field(s => s.RequiresConfirmation).Control(FieldControl.Checkbox);
            g.Field(s => s.Online).Control(FieldControl.Checkbox);
        });
        card.Group("Description", g =>
        {
            g.Columns(1);
            g.Field(s => s.Description).Control(FieldControl.RichText);
        });
    }
}
