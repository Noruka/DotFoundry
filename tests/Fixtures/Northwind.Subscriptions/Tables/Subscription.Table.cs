using System.ComponentModel.DataAnnotations;
using Northwind.Crm;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Subscriptions;

/// <summary>A CRM account's subscription to a plan. The billing engine calculates price and MRR.</summary>
[Table("subscription"), Caption("Subscription")]
public class Subscription : TableEntity
{
    [Key, AutoIncrement]
    [Field("no"), Caption("No.")]
    public int No { get; set; }

    [MaxLength(20)]
    [Field("account_no"), Caption("Account No.")]
    [TableRelation(typeof(Account), DisplayField = nameof(Account.Name))]
    public string AccountNo { get; set; } = string.Empty;

    [MaxLength(20)]
    [Field("plan_code"), Caption("Plan")]
    [TableRelation(typeof(Plan), DisplayField = nameof(Plan.Name))]
    public string PlanCode { get; set; } = string.Empty;

    [Field("status"), Caption("Status")]
    public SubscriptionStatus Status { get; set; } = SubscriptionStatus.Trial;

    [Field("seats"), Caption("Seats")]
    public int Seats { get; set; } = 1;

    [Field("discount_pct"), Caption("Discount %")]
    public decimal DiscountPct { get; set; }

    [Field("start_date"), Caption("Start Date")]
    public DateOnly StartDate { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);

    [Field("trial_ends_on"), Caption("Trial Ends")]
    public DateOnly? TrialEndsOn { get; set; }

    [Field("next_billing_date"), Caption("Next Billing")]
    public DateOnly? NextBillingDate { get; set; }

    [Field("auto_renew"), Caption("Auto Renew")]
    public bool AutoRenew { get; set; } = true;

    [Field("cancelled_on"), Caption("Cancelled On")]
    public DateOnly? CancelledOn { get; set; }

    /// <summary>Price of a billing period (excluding usage), set by the engine when plan, seats or discount change.</summary>
    [Field("period_price"), Caption("Period Price")]
    public decimal PeriodPrice { get; set; }

    /// <summary>Monthly recurring revenue (MRR) the subscription contributes while active.</summary>
    [Field("mrr"), Caption("MRR")]
    public decimal Mrr { get; set; }

    [MaxLength(100)]
    [Field("account_name"), Caption("Account Name")]
    [FlowField(FlowMethod.Lookup, typeof(Account), nameof(Account.Name))]
    [FlowFilter(nameof(Account.No), Field = nameof(AccountNo))]
    public string? AccountName { get; set; }

    [MaxLength(80)]
    [Field("plan_name"), Caption("Plan Name")]
    [FlowField(FlowMethod.Lookup, typeof(Plan), nameof(Plan.Name))]
    [FlowFilter(nameof(Plan.Code), Field = nameof(PlanCode))]
    public string? PlanName { get; set; }

    [Field("invoiced"), Caption("Invoiced")]
    [FlowField(FlowMethod.Sum, typeof(SubscriptionInvoice), nameof(SubscriptionInvoice.Amount))]
    [FlowFilter(nameof(SubscriptionInvoice.SubscriptionNo), Field = nameof(No))]
    public decimal Invoiced { get; set; }

    [Field("outstanding"), Caption("Outstanding")]
    [FlowField(FlowMethod.Sum, typeof(SubscriptionInvoice), nameof(SubscriptionInvoice.Amount))]
    [FlowFilter(nameof(SubscriptionInvoice.SubscriptionNo), Field = nameof(No))]
    [FlowFilter(nameof(SubscriptionInvoice.Status), Const = nameof(InvoiceStatus.Issued))]
    public decimal Outstanding { get; set; }

    [Field("unbilled_usage"), Caption("Unbilled Usage")]
    [FlowField(FlowMethod.Sum, typeof(UsageRecord), nameof(UsageRecord.Quantity))]
    [FlowFilter(nameof(UsageRecord.SubscriptionNo), Field = nameof(No))]
    [FlowFilter(nameof(UsageRecord.Billed), Const = false)]
    public decimal UnbilledUsage { get; set; }

    public override void OnInsert()
    {
        TestField(AccountNo, nameof(AccountNo));
        TestField(PlanCode, nameof(PlanCode));
    }

    public override void OnValidate(string fieldName)
    {
        switch (fieldName)
        {
            case nameof(Seats) when Seats < 1:
                throw new FieldValidationException(nameof(Seats), T("A subscription has at least one seat."));
            case nameof(DiscountPct) when DiscountPct is < 0 or > 100:
                throw new FieldValidationException(nameof(DiscountPct), T("The discount goes from 0 to 100%."));
            case nameof(Status) when Status == SubscriptionStatus.Cancelled:
                CancelledOn ??= DateOnly.FromDateTime(DateTime.UtcNow);
                AutoRenew = false;
                break;
        }
    }
}
