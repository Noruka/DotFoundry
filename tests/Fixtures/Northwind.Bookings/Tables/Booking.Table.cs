using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Bookings;

/// <summary>
/// A booking. End time and price come from the service; before saving, a subscriber checks that the resource provides the
/// service, is open on that day and time, and does not overlap another booking.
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

    /// <summary>Statuses of a booking that no longer occupies the resource.</summary>
    public static readonly BookingStatus[] Inactive = [BookingStatus.Cancelled, BookingStatus.NoShow];

    /// <summary>"Still active" in filter syntax, for FlowFields, widgets and views.</summary>
    public const string ActiveFilter = "<>Cancelled&<>NoShow";

    /// <summary>Whether the booking is still active (neither cancelled nor a no-show). No column: in a query, <c>!Booking.Inactive.Contains(b.Status)</c>.</summary>
    public bool IsActive => !Inactive.Contains(Status);

    /// <summary>Former boolean copy of the status; <c>[Obsoleted(Removed)]</c> drops the column.</summary>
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

    // The triggers read the service through the IDataContext they receive. Availability stays in a subscriber because it
    // uses an injected service.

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
                await ApplyServiceAsync(data, overwritePrice: true);
                break;
            case nameof(StartTime):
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
