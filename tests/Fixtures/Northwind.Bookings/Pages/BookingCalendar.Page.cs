using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Bookings;

/// <summary>
/// Bookings on a calendar: one lane per resource, colored by status. Dragging a booking changes its time, day or resource
/// through the same validations as the card (resource hours, overlaps); clicking an empty slot opens a new card with the
/// day, time and resource filled in.
/// </summary>
[Page(UsageCategory.Tasks), Caption("Booking Calendar")]
public class BookingCalendar : CalendarPage<Booking>
{
    protected override void Build(CalendarBuilder<Booking> calendar)
    {
        calendar.Start(b => b.Date, b => b.StartTime).End(b => b.EndTime);
        calendar.Title(b => b.CustomerName).Color(b => b.Status).Resource(b => b.ResourceCode);
        calendar.Field(b => b.ServiceName);
        calendar.Where(b => b.Status, Booking.ActiveFilter);
        calendar.View(CalendarView.Week).Hours(7, 21).Slots(15);
        calendar.CardPage<BookingCard>();
        calendar.FactBox<BookingResourceFactBox>().Link<Resource>(r => r.Code, b => b.ResourceCode);
    }
}
