using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Bookings;

[Caption("Today")]
public class TodayBookingsCue : CueWidget<Booking>
{
    protected override void Build(CueBuilder<Booking> cue) => cue
        .Where(b => b.Date, "t").Where(b => b.Status, Booking.ActiveFilter)
        .Icon(Icon.CalendarDays).Description("Bookings today").OpensPage<BookingList>();
}
