using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Bookings;

/// <summary>What is booked on a resource (a haircut, a consultation, a room by the hour...), with its duration and price.</summary>
[Table("service"), Caption("Service")]
public class Service : TableEntity, IValidations<Service>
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
        TestField(Code);
        TestField(Name);
    }

    public static void Validations(ValidationBuilder<Service> v)
    {
        v.RuleFor(x => x.DurationMinutes).InclusiveBetween(5, 24 * 60).WithMessage(T("A service lasts between 5 minutes and a day."));
        v.RuleFor(x => x.Price).GreaterThanOrEqualTo(0).WithMessage(T("The price cannot be negative."));
    }
}
