using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Bookings;

internal static class BookingDesk
{
    public static void CheckIn(IEnumerable<Booking> bookings)
    {
        foreach (var booking in bookings)
        {
            if (booking.Status is not (BookingStatus.Confirmed or BookingStatus.Requested))
                throw new PlatformException(T("Booking {0} is {1}; it cannot be checked in.", booking.No, booking.Status));
            booking.SetStatus(BookingStatus.CheckedIn);
        }
    }
}
