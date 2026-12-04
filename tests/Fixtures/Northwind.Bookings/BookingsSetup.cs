using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Events;
using DotFoundry.Extensions;
using DotFoundry.Jobs;
using DotFoundry.Pages;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Bookings;

// ---- Disponibilidad (servicio inyectable) ----

public interface IAvailability
{
    /// <summary>Por qué no se puede reservar esa cita, o null si el hueco está libre.</summary>
    string? Problem(IDataContext data, Booking booking);

    /// <summary>Horas de inicio libres de un recurso en un día, cada <paramref name="step"/>.</summary>
    IReadOnlyList<TimeOnly> FreeSlots(IDataContext data, Resource resource, DateOnly day, TimeSpan step);
}

public sealed class Availability : IAvailability
{
    public string? Problem(IDataContext data, Booking booking)
    {
        var resource = data.Query<Resource>().FirstOrDefault(r => r.Code == booking.ResourceCode);
        if (resource is null) return null;   // la clave foránea lo rechazará con su propio mensaje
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

public sealed class BookingsStartup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IAvailability, Availability>();
}

// ---- Eventos ----

public class BookingEvents
{
    // Hora de fin, precio y confirmación automática van en los ganchos de Booking; aquí solo lo que necesita un servicio.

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

// ---- Job: ausencias ----

[Job("mark-no-shows", Caption = "Mark no-shows", Cron = "0 * * * *")]
public sealed class MarkNoShowsJob(TimeProvider clock) : IJob
{
    public async Task RunAsync(JobContext context)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(now);
        var time = TimeOnly.FromDateTime(now);
        foreach (var booking in context.Data.Query<Booking>().Where(b => b.Status == BookingStatus.Confirmed && (b.Date < today || (b.Date == today && b.EndTime < time))))
            booking.SetStatus(BookingStatus.NoShow);
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }
}

// ---- Instalación ----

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
        // Solo por teléfono: no sale en el catálogo público (SourceTableView de PublicServiceList).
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

// ---- Permisos ----

[PermissionSet("NW-BOOKINGS", "Northwind Bookings: manager")]
public sealed class BookingsManagerPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.AllTables(TablePermission.All).AllPages();
}

[PermissionSet("NW-BOOKINGS-DESK", "Northwind Bookings: front desk")]
public sealed class FrontDeskPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions
        .Table<Booking>(TablePermission.Read | TablePermission.Insert | TablePermission.Modify)
        .Table<Resource>(TablePermission.Read).Table<Service>(TablePermission.Read).Table<ResourceService>(TablePermission.Read)
        .Page<BookingList>().Page<BookingCard>().Page<BookingResourceFactBox>().Page<ResourceList>().Page<ServiceList>();
}

// ---- Role Center de recepción ----

[Caption("Today")]
public class TodayBookingsCue : CueWidget<Booking>
{
    protected override void Build(CueBuilder<Booking> cue) => cue
        .Where(b => b.Date, "t").Where(b => b.Status, Booking.ActiveFilter)
        .Icon("calendar-days").Description("Bookings today").OpensPage<BookingList>();
}

[Caption("To confirm")]
public class ToConfirmCue : CueWidget<Booking>
{
    protected override void Build(CueBuilder<Booking> cue) => cue
        .Where(b => b.Status, FilterOperator.Equals, BookingStatus.Requested).Icon("calendar-clock").Description("Waiting for confirmation").OpensPage<BookingList>();
}

[Caption("Revenue this month")]
public class RevenueThisMonthCue : CueWidget<Booking>
{
    protected override void Build(CueBuilder<Booking> cue) => cue
        .Where(b => b.Status, FilterOperator.Equals, BookingStatus.Completed).Where(b => b.Date, FilterOperator.DateIs, "ThisMonth")
        .Sum(b => b.Price).Format("N2").Icon("banknote").Description("Completed bookings").OpensPage<BookingList>();
}

[Caption("No-shows (30 days)")]
public class NoShowsCue : CueWidget<Booking>
{
    protected override void Build(CueBuilder<Booking> cue) => cue
        .Where(b => b.Status, FilterOperator.Equals, BookingStatus.NoShow).Where(b => b.Date, FilterOperator.InLast, 30, "Days")
        .Icon("user-x").Description("Did not come").OpensPage<BookingList>();
}

[Caption("Today's schedule")]
public class TodayScheduleList : ListWidget<Booking>
{
    protected override void Build(ListWidgetBuilder<Booking> list)
    {
        list.Where(b => b.Date, "t").Where(b => b.Status, Booking.ActiveFilter);
        list.Column(b => b.StartTime);
        list.Column(b => b.ResourceName);
        list.Column(b => b.CustomerName);
        list.Column(b => b.Status).Control(FieldControl.Badge);
        list.OrderBy(b => b.StartTime).Take(10);
    }
}

[Caption("Bookings by resource")]
public class BookingsByResourceChart : ChartWidget<Booking>
{
    protected override void Build(ChartBuilder<Booking> chart) => chart
        .Where(b => b.Date, FilterOperator.DateIs, "ThisWeek").GroupBy(b => b.ResourceCode).Count().Kind(ChartKind.Bar).Icon("chart-column").OpensPage<BookingList>();
}

[Caption("Front desk")]
public class FrontDeskLinks : LinksWidget
{
    protected override void Build(LinksBuilder links) => links
        .Page<BookingList>("Bookings", "calendar-days")
        .Page<ResourceList>("Resources", "door-closed")
        .Page<ServiceList>("Services", "concierge-bell");
}

[Profile("NW FRONT DESK", Caption = "Front desk"), Caption("Front Desk")]
public class FrontDeskRoleCenter : RoleCenter
{
    protected override void Build(RoleCenterBuilder roleCenter)
    {
        roleCenter.Widget<TodayBookingsCue>();
        roleCenter.Widget<ToConfirmCue>();
        roleCenter.Widget<RevenueThisMonthCue>();
        roleCenter.Widget<NoShowsCue>();
        roleCenter.Widget<TodayScheduleList>().Size(6, 9);
        roleCenter.Widget<BookingsByResourceChart>().Size(4, 9);
        roleCenter.Widget<FrontDeskLinks>().Size(2, 9);
    }
}
