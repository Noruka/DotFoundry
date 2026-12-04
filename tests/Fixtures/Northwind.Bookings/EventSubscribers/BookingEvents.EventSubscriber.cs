using DotFoundry.Events;
using DotFoundry.Tables;

namespace Northwind.Bookings;

public class BookingEvents
{
    // End time, price and auto-confirmation live in Booking's triggers; only what needs a service goes here.

    [EventSubscriber(typeof(Booking), TableEvent.OnBeforeInsert)]
    public void BeforeInsert(Booking booking, IDataContext data, IAvailability availability) => Check(booking, data, availability);

    [EventSubscriber(typeof(Booking), TableEvent.OnBeforeModify)]
    public void BeforeModify(Booking booking, IDataContext data, IAvailability availability)
    {
        if (booking.IsActive) Check(booking, data, availability);
    }

    private static void Check(Booking booking, IDataContext data, IAvailability availability)
    {
        var problem = availability.Problem(data, booking);
        if (problem is not null) throw new PlatformException(problem);
    }
}
