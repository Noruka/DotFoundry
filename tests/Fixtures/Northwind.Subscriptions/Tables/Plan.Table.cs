using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Subscriptions;

/// <summary>
/// A catalog plan, shared by all companies in the environment (<c>DataPerCompany = false</c>): the provider defines the
/// catalog once and every company (each billing subsidiary) sells the same plans. Seeded by the per-environment
/// installation, not the per-company one.
/// </summary>
[Table("plan", DataPerCompany = false), Caption("Plan")]
public class Plan : TableEntity, IValidations<Plan>
{
    [Key, MaxLength(20)]
    [Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(80)]
    [Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [Field("interval"), Caption("Billing Interval")]
    public BillingInterval Interval { get; set; } = BillingInterval.Monthly;

    [Field("price_per_seat"), Caption("Price per Seat")]
    public decimal PricePerSeat { get; set; }

    [Field("included_seats"), Caption("Included Seats")]
    public int IncludedSeats { get; set; } = 1;

    [Field("base_price"), Caption("Base Price")]
    public decimal BasePrice { get; set; }

    [Field("features"), Caption("Features")]
    public PlanFeatures Features { get; set; }

    [Field("trial_days"), Caption("Trial Days")]
    public int TrialDays { get; set; } = 14;

    [Field("api_calls_included"), Caption("API Calls Included")]
    public int ApiCallsIncluded { get; set; }

    [Field("price_per_1000_calls"), Caption("Price per 1,000 Calls")]
    public decimal PricePer1000Calls { get; set; }

    [Field("active"), Caption("Active")]
    public bool Active { get; set; } = true;

    [Field("description"), Caption("Description")]
    public string? Description { get; set; }

    public override void OnInsert()
    {
        TestField(Code);
        TestField(Name);
    }

    public static void Validations(ValidationBuilder<Plan> v)
    {
        v.RuleFor(x => x.PricePerSeat).GreaterThanOrEqualTo(0).WithMessage(T("Prices cannot be negative."));
        v.RuleFor(x => x.BasePrice).GreaterThanOrEqualTo(0).WithMessage(T("Prices cannot be negative."));
        v.RuleFor(x => x.PricePer1000Calls).GreaterThanOrEqualTo(0).WithMessage(T("Prices cannot be negative."));
        v.RuleFor(x => x.TrialDays).InclusiveBetween(0, 90).WithMessage(T("A trial lasts up to 90 days."));
    }
}
