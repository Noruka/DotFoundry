using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Bookings;

[Page, Caption("Bookings")]
public class ResourceBookingsPart : ListPartPage<Booking>
{
    protected override void Build(ListBuilder<Booking> list)
    {
        list.Column(b => b.Date).Width(130);
        list.Column(b => b.StartTime).Width(100);
        list.Column(b => b.ServiceName);
        list.Column(b => b.CustomerName);
        list.Column(b => b.Status).Control(FieldControl.Badge);
        list.CardPage<BookingCard>();
        list.OrderBy(b => b.Date, descending: true);
        list.Paging(PagingMode.Pages, 10);
    }
}
