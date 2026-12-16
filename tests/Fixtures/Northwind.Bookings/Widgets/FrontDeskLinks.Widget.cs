using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Bookings;

[Caption("Front desk")]
public class FrontDeskLinks : LinksWidget
{
    protected override void Build(LinksBuilder links) => links
        .Page<BookingList>("Bookings", Icon.CalendarDays)
        .Page<ResourceList>("Resources", Icon.DoorClosed)
        .Page<ServiceList>("Services", Icon.ConciergeBell);
}
