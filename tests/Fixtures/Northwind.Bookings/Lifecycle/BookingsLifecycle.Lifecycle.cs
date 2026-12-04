using DotFoundry.Extensions;

namespace Northwind.Bookings;

public sealed class BookingsLifecycle : ExtensionLifecycle
{
    public override async Task OnInstallPerCompanyAsync(LifecycleContext context)
    {
        if (context.Data.Query<Resource>().Any()) return;
        var everyDay = Weekdays.Monday | Weekdays.Tuesday | Weekdays.Wednesday | Weekdays.Thursday | Weekdays.Friday | Weekdays.Saturday | Weekdays.Sunday;
        context.Data.Add(new Resource { Code = "ROOM-A", Name = "Meeting room A", Kind = ResourceKind.Room, Capacity = 8, OpensAt = new(8, 0), ClosesAt = new(20, 0), WorkingDays = everyDay, Color = "#0ea5e9" });
        context.Data.Add(new Resource { Code = "DR-LOPEZ", Name = "Dr. López", Kind = ResourceKind.Person, OpensAt = new(9, 0), ClosesAt = new(17, 0), WorkingDays = everyDay, Color = "#22c55e" });
        context.Data.Add(new Service { Code = "MEET-1H", Name = "Room for one hour", DurationMinutes = 60, Price = 25 });
        context.Data.Add(new Service { Code = "CONSULT", Name = "Consultation", DurationMinutes = 30, BufferMinutes = 10, Price = 60, RequiresConfirmation = true });
        // Phone only: excluded from the public catalog (SourceTableView of PublicServiceList).
        context.Data.Add(new Service { Code = "EVENT", Name = "Private event", DurationMinutes = 240, Price = 400, RequiresConfirmation = true, Online = false });
        await context.Data.SaveChangesAsync(context.CancellationToken);
        context.Data.Add(new ResourceService { ResourceCode = "ROOM-A", ServiceCode = "MEET-1H" });
        context.Data.Add(new ResourceService { ResourceCode = "DR-LOPEZ", ServiceCode = "CONSULT" });
        await context.Data.SaveChangesAsync(context.CancellationToken);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        context.Data.Add(new Booking { ResourceCode = "ROOM-A", ServiceCode = "MEET-1H", Date = today, StartTime = new(10, 0), CustomerName = "Northwind sprint review", Attendees = 6 });
        context.Data.Add(new Booking { ResourceCode = "ROOM-A", ServiceCode = "MEET-1H", Date = today, StartTime = new(15, 0), CustomerName = "Contoso interview", Attendees = 3 });
        context.Data.Add(new Booking { ResourceCode = "DR-LOPEZ", ServiceCode = "CONSULT", Date = today.AddDays(1), StartTime = new(9, 30), CustomerName = "Laura Martín", CustomerEmail = "laura@example.com" });
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }
}
