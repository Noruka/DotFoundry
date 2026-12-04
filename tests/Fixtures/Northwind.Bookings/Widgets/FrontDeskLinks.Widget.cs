using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Bookings;

[Caption("Front desk")]
public class FrontDeskLinks : LinksWidget
{
    protected override void Build(LinksBuilder links) => links
        .Page<BookingList>("Bookings", "calendar-days")
        .Page<ResourceList>("Resources", "door-closed")
        .Page<ServiceList>("Services", "concierge-bell");
}
