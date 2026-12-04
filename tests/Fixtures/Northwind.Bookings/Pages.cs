using DotFoundry.Pages;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Bookings;

[Page(UsageCategory.Lists), Caption("Bookings")]
public class BookingList : ListPage<Booking>
{
    protected override void Build(ListBuilder<Booking> list)
    {
        list.Column(b => b.No).Width(90);
        list.Column(b => b.Date).Width(130);
        list.Column(b => b.StartTime).Width(100);
        list.Column(b => b.EndTime).Width(100);
        list.Column(b => b.ResourceName);
        list.Column(b => b.ServiceName);
        list.Column(b => b.CustomerName);
        list.Column(b => b.Status).Control(FieldControl.Badge).Width(130);
        list.Column(b => b.Price).Format("N2").Width(110);
        list.Column(b => b.Paid).Width(80);
        list.View("Today", v => v.Where(b => b.Date, "t").Where(b => b.Status, Booking.ActiveFilter));
        list.View("Upcoming", v => v.Where(b => b.Date, "t..").Where(b => b.Status, Booking.ActiveFilter));
        list.View("Unpaid", v => v.Where(b => b.Status, "Completed").Where(b => b.Paid, "No"));
        list.FilterField(b => b.CustomerEmail);
        list.CardPage<BookingCard>();
        list.OrderBy(b => b.Date, descending: true);
        list.Paging(PagingMode.Pages, 50);
        list.FactBox<BookingResourceFactBox>().Link<Resource>(r => r.Code, b => b.ResourceCode);
    }

    [PageAction("Confirm", Icon = "calendar-check", Promoted = true, Permission = "Modify")]
    public void Confirm(IQueryable<Booking> selected)
    {
        foreach (var booking in selected.Where(b => b.Status == BookingStatus.Requested)) booking.SetStatus(BookingStatus.Confirmed);
    }

    [PageAction("Check in", Icon = "door-open", Promoted = true, Permission = "Modify")]
    public void CheckIn(IQueryable<Booking> selected) => BookingDesk.CheckIn(selected.ToList());

    [PageAction("Cancel", Icon = "calendar-x", Group = "Status", Confirm = "Cancel {count} booking(s)?", Destructive = true, Permission = "Modify")]
    public void Cancel(IQueryable<Booking> selected)
    {
        foreach (var booking in selected.Where(b => !Booking.Inactive.Contains(b.Status) && b.Status != BookingStatus.Completed)) booking.SetStatus(BookingStatus.Cancelled);
    }

    [PageAction("Mark as paid", Icon = "banknote", Group = "Status", Permission = "Modify")]
    public void MarkPaid(IQueryable<Booking> selected)
    {
        foreach (var booking in selected) booking.Paid = true;
    }

    [PageAction("Revenue", Icon = "chart-line", Area = ActionArea.Reports)]
    public void Revenue(ActionContext<Booking> context)
    {
        var done = context.Data.Query<Booking>().Where(b => b.Status == BookingStatus.Completed);
        var total = done.Sum(b => (decimal?)b.Price) ?? 0;
        var unpaid = done.Where(b => !b.Paid).Sum(b => (decimal?)b.Price) ?? 0;
        context.Message(T("{0} completed bookings, {1:N2} billed, {2:N2} still unpaid.", done.Count(), total, unpaid));
    }
}

[Page, Caption("Booking")]
public class BookingCard : CardPage<Booking>
{
    protected override void Build(CardBuilder<Booking> card)
    {
        card.Group("Appointment", g =>
        {
            g.Description("End time and price come from the service; the resource must be free and open.");
            g.Field(b => b.No);
            g.Field(b => b.ResourceCode).Importance(Importance.Promoted);
            g.Field(b => b.ServiceCode).Importance(Importance.Promoted);
            g.Field(b => b.Date).Importance(Importance.Promoted);
            g.Field(b => b.StartTime);
            g.Field(b => b.EndTime).ReadOnly();
            g.Field(b => b.Status).Control(FieldControl.Select);
            g.Field(b => b.Attendees).Control(FieldControl.Stepper).Range(1, 100);
        });
        card.Group("Customer", g =>
        {
            g.Field(b => b.CustomerName);
            g.Field(b => b.CustomerEmail).Control(FieldControl.Email);
            g.Field(b => b.CustomerPhone).Control(FieldControl.Phone);
            g.Field(b => b.Notes).Control(FieldControl.Textarea).FullWidth();
        });
        card.Group("Payment", g =>
        {
            g.Field(b => b.Price).Control(FieldControl.Currency);
            g.Field(b => b.Paid).Control(FieldControl.Switch);
        });
        card.FactBox<BookingResourceFactBox>().Link<Resource>(r => r.Code, b => b.ResourceCode);
    }

    [PageAction("Check in", Icon = "door-open", Promoted = true, Permission = "Modify")]
    public void CheckIn(Booking booking) => BookingDesk.CheckIn([booking]);

    [PageAction("Complete", Icon = "circle-check", Promoted = true, Permission = "Modify")]
    public void Complete(Booking booking)
    {
        if (booking.Status != BookingStatus.CheckedIn)
            throw new PlatformException(T("Only checked-in bookings can be completed."));
        booking.SetStatus(BookingStatus.Completed);
    }

    [PageAction("Move to next day", Icon = "calendar-arrow-up", Area = ActionArea.Process, Permission = "Modify")]
    public void NextDay(Booking booking, ActionContext<Booking> context)
    {
        booking.Date = booking.Date.AddDays(1);
        context.Message(T("Moved to {0:d}. The resource availability is checked when saving.", booking.Date));
    }
}

/// <summary>
/// Las citas en un calendario (punto 5): un carril por recurso, color por estado. Arrastrar una cita la cambia de hora, de
/// día o de recurso pasando por las mismas validaciones que la ficha (horario del recurso, solapes); un hueco abre la ficha
/// nueva con el día, la hora y el recurso puestos.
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

[Page, Caption("Resource")]
public class BookingResourceFactBox : FactBoxPage<Resource>
{
    protected override void Build(FactBoxBuilder<Resource> factBox)
    {
        factBox.Field(r => r.Name);
        factBox.Field(r => r.Kind);
        factBox.Field(r => r.OpensAt);
        factBox.Field(r => r.ClosesAt);
        factBox.Field(r => r.WorkingDays);
        factBox.Field(r => r.Capacity);
        factBox.Field(r => r.Photo).Control(FieldControl.Image);
    }
}

// ---- Recursos y servicios ----

[Page(UsageCategory.Lists), Caption("Resources")]
public class ResourceList : ListPage<Resource>
{
    protected override void Build(ListBuilder<Resource> list)
    {
        list.Column(r => r.Code).Width(110);
        list.Column(r => r.Name);
        list.Column(r => r.Kind).Width(120);
        list.Column(r => r.Capacity).Width(100);
        list.Column(r => r.OpensAt).Width(110);
        list.Column(r => r.ClosesAt).Width(110);
        list.Column(r => r.WorkingDays);
        list.Column(r => r.NextBooking);
        list.Column(r => r.Active).Width(90);
        list.CardPage<ResourceCard>();
        list.OrderBy(r => r.Name);
    }

    [PageAction("Free slots today", Icon = "calendar-search", Area = ActionArea.Reports)]
    public void FreeSlots(Resource resource, ActionContext<Resource> context, IAvailability availability, TimeProvider clock)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var slots = availability.FreeSlots(context.Data, resource, today, TimeSpan.FromMinutes(30));
        context.Message(slots.Count == 0 ? T("{0} is fully booked today.", resource.Name) : T("{0} free at {1}.", resource.Name, string.Join(", ", slots.Take(8).Select(s => s.ToString("HH:mm")))));
    }
}

[Page, Caption("Resource Card")]
public class ResourceCard : CardPage<Resource>
{
    protected override void Build(CardBuilder<Resource> card)
    {
        card.Group("General", g =>
        {
            g.Field(r => r.Code);
            g.Field(r => r.Name);
            g.Field(r => r.Kind).Control(FieldControl.ToggleGroup);
            g.Field(r => r.Capacity).Control(FieldControl.Stepper).Range(1, 500);
            g.Field(r => r.Color).Control(FieldControl.Color);
            g.Field(r => r.Active).Control(FieldControl.Switch);
        });
        card.Group("Opening hours", g =>
        {
            g.Field(r => r.OpensAt);
            g.Field(r => r.ClosesAt);
            g.Field(r => r.WorkingDays).FullWidth();
        });
        card.Group("Photo", g =>
        {
            g.Collapsed();
            g.Field(r => r.Photo).Control(FieldControl.Image);
        });
        card.Part<ResourceServicesPart>().Caption("Services offered").Link<ResourceService>(s => s.ResourceCode, r => r.Code);
        card.Part<ResourceBookingsPart>().Caption("Bookings").Link<Booking>(b => b.ResourceCode, r => r.Code);
    }
}

[Page(DelayedInsert = true), Caption("Services")]
public class ResourceServicesPart : ListPartPage<ResourceService>
{
    protected override void Build(ListBuilder<ResourceService> list)
    {
        list.Column(s => s.ServiceCode).Width(220);
        list.Column(s => s.ServiceName);
        list.OrderBy(s => s.ServiceCode);
    }
}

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

[Page(UsageCategory.Lists), Caption("Services")]
public class ServiceList : ListPage<Service>
{
    protected override void Build(ListBuilder<Service> list)
    {
        list.Column(s => s.Code).Width(110);
        list.Column(s => s.Name);
        list.Column(s => s.DurationMinutes).Width(140);
        list.Column(s => s.BufferMinutes).Width(130);
        list.Column(s => s.Price).Format("N2").Width(110);
        list.Column(s => s.RequiresConfirmation).Width(180);
        list.Column(s => s.Online).Width(140);
        list.CardPage<ServiceCard>();
        list.OrderBy(s => s.Name);
    }
}

[Page, Caption("Service Card")]
public class ServiceCard : CardPage<Service>
{
    protected override void Build(CardBuilder<Service> card)
    {
        card.Group("General", g =>
        {
            g.Field(s => s.Code);
            g.Field(s => s.Name);
            g.Field(s => s.DurationMinutes).Control(FieldControl.Slider).Range(5, 240, 5).Help("Minutes the resource is busy.");
            g.Field(s => s.BufferMinutes).Control(FieldControl.Stepper).Range(0, 120, 5).Help("Cleaning or preparation time after each booking.");
            g.Field(s => s.Price).Control(FieldControl.Currency);
            g.Field(s => s.RequiresConfirmation).Control(FieldControl.Checkbox);
            g.Field(s => s.Online).Control(FieldControl.Checkbox);
        });
        card.Group("Description", g =>
        {
            g.Columns(1);
            g.Field(s => s.Description).Control(FieldControl.RichText);
        });
    }
}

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

/// <summary>
/// Catálogo público de servicios (punto 2, <c>PageAccess.Public</c>): lista de solo lectura sin sesión en
/// <c>/{tenant}/{entorno}/public/our-services</c>, solo con los reservables en línea (<c>SourceTableView</c>, un filtro fijo
/// que el visitante no puede quitar). El rol Anonymous necesita el conjunto NW-BOOKINGS-PUBLIC.
/// </summary>
[Page(Access = PageAccess.Public), Caption("Our services")]
public class PublicServiceList : ListPage<Service>
{
    protected override void Build(ListBuilder<Service> list)
    {
        list.Column(s => s.Name);
        list.Column(s => s.DurationMinutes).Width(140);
        list.Column(s => s.Price).Format("N2").Width(110);
        list.Column(s => s.RequiresConfirmation).Width(180);
        list.SourceTableView(v => v.Where(s => s.Online, "Yes"));
        list.OrderBy(s => s.Name);
    }
}

/// <summary>Lo que el rol Anonymous necesita para el catálogo público: leer los servicios y abrir esa página.</summary>
[PermissionSet("NW-BOOKINGS-PUBLIC", "Northwind Bookings: public service catalogue")]
public sealed class PublicServicePermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.Table<Service>(TablePermission.Read).Page<PublicServiceList>();
}
