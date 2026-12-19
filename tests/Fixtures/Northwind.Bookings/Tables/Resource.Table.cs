using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Bookings;

/// <summary>Something that can be booked: a room, a person (a professional) or equipment, with its weekly hours.</summary>
[Table("resource"), Caption("Resource")]
public class Resource : TableEntity, IComputedFields<Resource>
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
    [Computed]
    public int BookingCount { get; set; }

    [Field("next_booking"), Caption("Next Booking")]
    [Computed]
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
        TestField(Code);
        TestField(Name);
    }

    public override void OnValidate(string fieldName)
    {
        if (fieldName is nameof(OpensAt) or nameof(ClosesAt) && ClosesAt <= OpensAt)
            throw new FieldValidationException(fieldName, T("The resource must close after it opens."));
        if (fieldName == nameof(Capacity) && Capacity < 1)
            throw new FieldValidationException(nameof(Capacity), T("The capacity is at least one."));
    }

    public static void Computed(ComputedBuilder<Resource> c)
    {
        c.Field(x => x.BookingCount).Count<Booking>((x, b) => b.ResourceCode == x.Code);
        c.Field(x => x.NextBooking).Min<Booking>(b => b.Date, (x, b) => b.ResourceCode == x.Code && b.Status != BookingStatus.Cancelled && b.Status != BookingStatus.NoShow && b.Date.MatchesFilter("t.."));
    }
}
