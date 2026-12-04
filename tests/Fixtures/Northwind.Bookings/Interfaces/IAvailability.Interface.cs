using DotFoundry.Tables;

namespace Northwind.Bookings;

public interface IAvailability
{
    /// <summary>Why the booking cannot be made, or null if the slot is free.</summary>
    string? Problem(IDataContext data, Booking booking);

    /// <summary>Free start times of a resource on a day, every <paramref name="step"/>.</summary>
    IReadOnlyList<TimeOnly> FreeSlots(IDataContext data, Resource resource, DateOnly day, TimeSpan step);
}
