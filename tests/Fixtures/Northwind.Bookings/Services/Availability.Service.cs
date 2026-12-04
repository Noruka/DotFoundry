using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Bookings;

public sealed class Availability : IAvailability
{
    public string? Problem(IDataContext data, Booking booking)
    {
        var resource = data.Query<Resource>().FirstOrDefault(r => r.Code == booking.ResourceCode);
        if (resource is null) return null;   // the foreign key rejects it with its own message
        if (!resource.Active) return T("{0} is not active.", resource.Name);
        if (!resource.WorksOn(booking.Date.DayOfWeek)) return T("{0} does not work on {1}s.", resource.Name, booking.Date.DayOfWeek);
        if (booking.StartTime < resource.OpensAt || booking.EndTime > resource.ClosesAt || booking.EndTime <= booking.StartTime)
            return T("{0} is open from {1:HH:mm} to {2:HH:mm}.", resource.Name, resource.OpensAt, resource.ClosesAt);
        if (booking.Attendees > resource.Capacity) return T("{0} holds {1} people at most.", resource.Name, resource.Capacity);
        if (!data.Query<ResourceService>().Any(s => s.ResourceCode == booking.ResourceCode && s.ServiceCode == booking.ServiceCode))
            return T("{0} does not offer that service.", resource.Name);
        var clash = data.Query<Booking>()
            .Where(b => b.ResourceCode == booking.ResourceCode && b.Date == booking.Date && !Booking.Inactive.Contains(b.Status) && b.SystemId != booking.SystemId)
            .Where(b => b.StartTime < booking.EndTime && booking.StartTime < b.EndTime)
            .Select(b => new { b.No, b.StartTime, b.EndTime }).FirstOrDefault();
        return clash is null ? null : T("{0} is already booked from {1:HH:mm} to {2:HH:mm} (booking {3}).", resource.Name, clash.StartTime, clash.EndTime, clash.No);
    }

    public IReadOnlyList<TimeOnly> FreeSlots(IDataContext data, Resource resource, DateOnly day, TimeSpan step)
    {
        if (!resource.Active || !resource.WorksOn(day.DayOfWeek)) return [];
        var busy = data.Query<Booking>().Where(b => b.ResourceCode == resource.Code && b.Date == day && !Booking.Inactive.Contains(b.Status))
            .Select(b => new { b.StartTime, b.EndTime }).ToList();
        var slots = new List<TimeOnly>();
        for (var t = resource.OpensAt; t.Add(step) <= resource.ClosesAt && t >= resource.OpensAt; t = t.Add(step))
        {
            var end = t.Add(step);
            if (!busy.Any(b => b.StartTime < end && t < b.EndTime)) slots.Add(t);
        }
        return slots;
    }
}
