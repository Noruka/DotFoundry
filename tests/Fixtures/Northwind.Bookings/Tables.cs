using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Bookings;

public enum ResourceKind
{
    Room,
    Person,
    Equipment,
}

[Flags]
public enum Weekdays
{
    None = 0,
    [Caption("Mon")] Monday = 1,
    [Caption("Tue")] Tuesday = 2,
    [Caption("Wed")] Wednesday = 4,
    [Caption("Thu")] Thursday = 8,
    [Caption("Fri")] Friday = 16,
    [Caption("Sat")] Saturday = 32,
    [Caption("Sun")] Sunday = 64,
}

public enum BookingStatus
{
    [Style(FieldStyle.Ambiguous)] Requested,
    [Style(FieldStyle.StandardAccent)] Confirmed,
    [Caption("Checked in"), Style(FieldStyle.Strong)] CheckedIn,
    [Style(FieldStyle.Favorable)] Completed,
    [Style(FieldStyle.Subordinate)] Cancelled,
    [Caption("No-show"), Style(FieldStyle.Unfavorable)] NoShow,
}

/// <summary>Algo que se reserva: una sala, una persona (un profesional) o un equipo, con su horario semanal.</summary>
[Table("resource"), Caption("Resource")]
public class Resource : TableEntity
{
    [Key, MaxLength(20)]
    [Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(80)]
    [Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [Field("kind"), Caption("Kind")]
    public ResourceKind Kind { get; set; } = ResourceKind.Room;

    [Field("capacity"), Caption("Capacity")]
    public int Capacity { get; set; } = 1;

    [Field("opens_at"), Caption("Opens At")]
    public TimeOnly OpensAt { get; set; } = new(9, 0);

    [Field("closes_at"), Caption("Closes At")]
    public TimeOnly ClosesAt { get; set; } = new(18, 0);

    [Field("working_days"), Caption("Working Days")]
    public Weekdays WorkingDays { get; set; } = Weekdays.Monday | Weekdays.Tuesday | Weekdays.Wednesday | Weekdays.Thursday | Weekdays.Friday;

    [MaxLength(9)]
    [Field("color"), Caption("Color")]
    public string? Color { get; set; }

    [Field("active"), Caption("Active")]
    public bool Active { get; set; } = true;

    [Field("photo"), Caption("Photo")]
    public byte[]? Photo { get; set; }

    [Field("booking_count"), Caption("Bookings")]
    [FlowField(FlowMethod.Count, typeof(Booking))]
    [FlowFilter(nameof(Booking.ResourceCode), Field = nameof(Code))]
    public int BookingCount { get; set; }

    [Field("next_booking"), Caption("Next Booking")]
    [FlowField(FlowMethod.Min, typeof(Booking), nameof(Booking.Date))]
    [FlowFilter(nameof(Booking.ResourceCode), Field = nameof(Code))]
    [FlowFilter(nameof(Booking.Status), Filter = Booking.ActiveFilter)]
    [FlowFilter(nameof(Booking.Date), Filter = "t..")]
    public DateOnly? NextBooking { get; set; }

    public bool WorksOn(DayOfWeek day) => WorkingDays.HasFlag(day switch
    {
        DayOfWeek.Monday => Weekdays.Monday,
        DayOfWeek.Tuesday => Weekdays.Tuesday,
        DayOfWeek.Wednesday => Weekdays.Wednesday,
        DayOfWeek.Thursday => Weekdays.Thursday,
        DayOfWeek.Friday => Weekdays.Friday,
        DayOfWeek.Saturday => Weekdays.Saturday,
        _ => Weekdays.Sunday,
    });

    public override void OnInsert()
    {
        TestField(Code, nameof(Code));
        TestField(Name, nameof(Name));
    }

    public override void OnValidate(string fieldName)
    {
        if (fieldName is nameof(OpensAt) or nameof(ClosesAt) && ClosesAt <= OpensAt)
            throw new FieldValidationException(fieldName, T("The resource must close after it opens."));
        if (fieldName == nameof(Capacity) && Capacity < 1)
            throw new FieldValidationException(nameof(Capacity), T("The capacity is at least one."));
    }
}

/// <summary>Lo que se reserva sobre un recurso: un corte de pelo, una consulta, una sala por horas… con su duración y su precio.</summary>
[Table("service"), Caption("Service")]
public class Service : TableEntity
{
    [Key, MaxLength(20)]
    [Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(80)]
    [Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [Field("duration_minutes"), Caption("Duration (min)")]
    public int DurationMinutes { get; set; } = 30;

    [Field("buffer_minutes"), Caption("Buffer (min)")]
    public int BufferMinutes { get; set; }

    [Field("price"), Caption("Price")]
    public decimal Price { get; set; }

    [Field("requires_confirmation"), Caption("Requires Confirmation")]
    public bool RequiresConfirmation { get; set; }

    [Field("online"), Caption("Bookable Online")]
    public bool Online { get; set; } = true;

    [Field("description"), Caption("Description")]
    public string? Description { get; set; }

    public override void OnInsert()
    {
        TestField(Code, nameof(Code));
        TestField(Name, nameof(Name));
    }

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(DurationMinutes) && DurationMinutes is < 5 or > 24 * 60)
            throw new FieldValidationException(nameof(DurationMinutes), T("A service lasts between 5 minutes and a day."));
        if (fieldName == nameof(Price) && Price < 0)
            throw new FieldValidationException(nameof(Price), T("The price cannot be negative."));
    }
}

/// <summary>Qué servicios presta cada recurso (clave compuesta: los dos códigos).</summary>
[Table("resource_service"), Caption("Resource Service")]
public class ResourceService : TableEntity
{
    [Key, MaxLength(20)]
    [Field("resource_code"), Caption("Resource")]
    [TableRelation(typeof(Resource), DisplayField = nameof(Resource.Name), OnDelete = RelationDelete.Cascade)]
    public string ResourceCode { get; set; } = string.Empty;

    [Key, MaxLength(20)]
    [Field("service_code"), Caption("Service")]
    [TableRelation(typeof(Service), DisplayField = nameof(Service.Name), OnDelete = RelationDelete.Cascade)]
    public string ServiceCode { get; set; } = string.Empty;

    [MaxLength(80)]
    [Field("service_name"), Caption("Service Name")]
    [FlowField(FlowMethod.Lookup, typeof(Service), nameof(Service.Name))]
    [FlowFilter(nameof(Service.Code), Field = nameof(ServiceCode))]
    public string? ServiceName { get; set; }
}

/// <summary>
/// Una cita. La hora de fin y el precio salen del servicio; un suscriptor comprueba antes de guardar que el recurso presta
/// el servicio, que está abierto ese día y a esa hora y que no se solapa con otra cita.
/// </summary>
[Table("booking"), Caption("Booking")]
public class Booking : TableEntity
{
    [Key, AutoIncrement]
    [Field("no"), Caption("No.")]
    public int No { get; set; }

    [MaxLength(20)]
    [Field("resource_code"), Caption("Resource")]
    [TableRelation(typeof(Resource), DisplayField = nameof(Resource.Name))]
    public string ResourceCode { get; set; } = string.Empty;

    [MaxLength(20)]
    [Field("service_code"), Caption("Service")]
    [TableRelation(typeof(Service), DisplayField = nameof(Service.Name))]
    public string ServiceCode { get; set; } = string.Empty;

    [Field("date"), Caption("Date")]
    public DateOnly Date { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);

    [Field("start_time"), Caption("Start")]
    public TimeOnly StartTime { get; set; } = new(10, 0);

    [Field("end_time"), Caption("End")]
    public TimeOnly EndTime { get; set; }

    [Field("status"), Caption("Status")]
    public BookingStatus Status { get; set; } = BookingStatus.Requested;

    /// <summary>Estados de una cita que ya no ocupa el recurso.</summary>
    public static readonly BookingStatus[] Inactive = [BookingStatus.Cancelled, BookingStatus.NoShow];

    /// <summary>«Sigue en pie» con la sintaxis de filtros, para campos calculados, widgets y vistas.</summary>
    public const string ActiveFilter = "<>Cancelled&<>NoShow";

    /// <summary>Si la cita sigue en pie (ni cancelada ni con ausencia). Sin columna: en una consulta, <c>!Booking.Inactive.Contains(b.Status)</c>.</summary>
    public bool IsActive => !Inactive.Contains(Status);

    /// <summary>La copia booleana de antes (15/10/2026): la columna se borra con <c>[Obsoleted(Removed)]</c>.</summary>
    [Field("upcoming"), Obsoleted(ObsoleteState.Removed, "Filter Status with Booking.ActiveFilter.")]
    public bool UpcomingColumn { get; set; }

    [MaxLength(100)]
    [Field("customer_name"), Caption("Customer")]
    public string CustomerName { get; set; } = string.Empty;

    [MaxLength(80)]
    [Field("customer_email"), Caption("E-Mail")]
    public string? CustomerEmail { get; set; }

    [MaxLength(30)]
    [Field("customer_phone"), Caption("Phone")]
    public string? CustomerPhone { get; set; }

    [Field("attendees"), Caption("Attendees")]
    public int Attendees { get; set; } = 1;

    [Field("price"), Caption("Price")]
    public decimal Price { get; set; }

    [Field("paid"), Caption("Paid")]
    public bool Paid { get; set; }

    [MaxLength(500)]
    [Field("notes"), Caption("Notes")]
    public string? Notes { get; set; }

    [MaxLength(80)]
    [Field("resource_name"), Caption("Resource Name")]
    [FlowField(FlowMethod.Lookup, typeof(Resource), nameof(Resource.Name))]
    [FlowFilter(nameof(Resource.Code), Field = nameof(ResourceCode))]
    public string? ResourceName { get; set; }

    [MaxLength(80)]
    [Field("service_name"), Caption("Service Name")]
    [FlowField(FlowMethod.Lookup, typeof(Service), nameof(Service.Name))]
    [FlowFilter(nameof(Service.Code), Field = nameof(ServiceCode))]
    public string? ServiceName { get; set; }

    public void SetStatus(BookingStatus status) => Status = status;

    public bool Overlaps(Booking other) => other.ResourceCode == ResourceCode && other.Date == Date && other.StartTime < EndTime && StartTime < other.EndTime;

    // Los ganchos leen el servicio con el IDataContext que reciben (hasta el 15/10/2026 iban en suscriptores porque
    // un gancho de tabla no podía consultar otras tablas). La disponibilidad sigue en un suscriptor: usa un servicio inyectado.

    public override async Task OnInsertAsync(IDataContext data, CancellationToken cancellationToken)
    {
        TestField(ResourceCode, nameof(ResourceCode));
        TestField(ServiceCode, nameof(ServiceCode));
        TestField(CustomerName, nameof(CustomerName));
        var service = await ApplyServiceAsync(data, overwritePrice: Price == 0);
        if (Status == BookingStatus.Requested && service is { RequiresConfirmation: false })
            SetStatus(BookingStatus.Confirmed);
    }

    public override Task OnModifyAsync(IDataContext data, CancellationToken cancellationToken) => ApplyServiceAsync(data, overwritePrice: false);

    public override async Task OnValidateAsync(string fieldName, IDataContext data, CancellationToken cancellationToken)
    {
        switch (fieldName)
        {
            case nameof(Status):
                SetStatus(Status);
                break;
            case nameof(ServiceCode):
                // Al elegir el servicio: hora de fin y precio.
                await ApplyServiceAsync(data, overwritePrice: true);
                break;
            case nameof(StartTime):
                // Al cambiar la hora de inicio, la de fin la sigue.
                await ApplyServiceAsync(data, overwritePrice: false);
                break;
            case nameof(Attendees) when Attendees < 1:
                throw new FieldValidationException(nameof(Attendees), T("At least one person attends."));
            case nameof(CustomerEmail) when CustomerEmail is { Length: > 0 } && !CustomerEmail.Contains('@'):
                throw new FieldValidationException(nameof(CustomerEmail), T("That does not look like an e-mail address."));
        }
    }

    private async Task<Service?> ApplyServiceAsync(IDataContext data, bool overwritePrice)
    {
        var service = await data.FindAsync<Service>(ServiceCode);
        if (service is null) return null;
        EndTime = StartTime.AddMinutes(service.DurationMinutes + service.BufferMinutes);
        if (overwritePrice) Price = service.Price * Math.Max(1, Attendees);
        return service;
    }
}
