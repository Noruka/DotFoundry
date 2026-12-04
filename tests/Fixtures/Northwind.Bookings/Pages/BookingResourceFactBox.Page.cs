using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Bookings;

[Page, Caption("Resource")]
public class BookingResourceFactBox : FactBoxPage<Resource>
{
    protected override void Build(FactBoxBuilder<Resource> factBox)
    {
        factBox.Field(r => r.Name);
        factBox.Field(r => r.Kind);
        factBox.Field(r => r.OpensAt);
        factBox.Field(r => r.ClosesAt);
        factBox.Field(r => r.WorkingDays);
        factBox.Field(r => r.Capacity);
        factBox.Field(r => r.Photo).Control(FieldControl.Image);
    }
}
