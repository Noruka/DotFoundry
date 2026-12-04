using System.ComponentModel.DataAnnotations;
using Northwind.Crm;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Subscriptions;

public enum BillingInterval
{
    Monthly,
    Quarterly,
    Yearly,
}

[Flags]
public enum PlanFeatures
{
    None = 0,
    [Caption("API access")] Api = 1,
    [Caption("Single sign-on")] Sso = 2,
    [Caption("Audit log")] AuditLog = 4,
    [Caption("Priority support")] PrioritySupport = 8,
    [Caption("Custom domain")] CustomDomain = 16,
}

public enum SubscriptionStatus
{
    [Style(FieldStyle.Ambiguous)] Trial,
    [Style(FieldStyle.Favorable)] Active,
    [Caption("Past due"), Style(FieldStyle.Unfavorable)] PastDue,
    [Style(FieldStyle.Subordinate)] Cancelled,
}

public enum UsageMetric
{
    [Caption("API calls")] ApiCalls,
    [Caption("Storage (GB)")] StorageGb,
    [Caption("Extra seats")] ExtraSeats,
}

public enum InvoiceStatus
{
    [Style(FieldStyle.Subordinate)] Draft,
    [Style(FieldStyle.Attention)] Issued,
    [Style(FieldStyle.Favorable)] Paid,
    [Style(FieldStyle.Unfavorable)] Void,
}

/// <summary>
/// Un plan del catálogo. Es común a todas las empresas del entorno (<c>DataPerCompany = false</c>): el catálogo lo
/// define el proveedor una vez y cada empresa (cada filial que factura) vende los mismos planes. Lo siembra la
/// instalación por entorno, no la de por empresa.
/// </summary>
[Table("plan", DataPerCompany = false), Caption("Plan")]
public class Plan : TableEntity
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
        TestField(Code, nameof(Code));
        TestField(Name, nameof(Name));
    }

    public override void OnValidate(string fieldName)
    {
        if (fieldName is nameof(PricePerSeat) or nameof(BasePrice) or nameof(PricePer1000Calls) && (PricePerSeat < 0 || BasePrice < 0 || PricePer1000Calls < 0))
            throw new FieldValidationException(fieldName, T("Prices cannot be negative."));
        if (fieldName == nameof(TrialDays) && TrialDays is < 0 or > 90)
            throw new FieldValidationException(nameof(TrialDays), T("A trial lasts up to 90 days."));
    }
}

/// <summary>La suscripción de una cuenta del CRM a un plan. Precio y MRR los calcula el motor de facturación.</summary>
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

    /// <summary>Precio de un periodo de facturación (sin consumo), que fija el motor al cambiar plan, puestos o descuento.</summary>
    [Field("period_price"), Caption("Period Price")]
    public decimal PeriodPrice { get; set; }

    /// <summary>Ingreso mensual recurrente (MRR) que aporta la suscripción si está activa.</summary>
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

/// <summary>Consumo medido de una suscripción (llamadas a la API, almacenamiento…), que la facturación cobra por encima de lo incluido.</summary>
[Table("usage_record"), Caption("Usage Record")]
public class UsageRecord : TableEntity
{
    [Key, AutoIncrement]
    [Field("entry_no"), Caption("Entry No.")]
    public int EntryNo { get; set; }

    [Field("subscription_no"), Caption("Subscription No.")]
    [TableRelation(typeof(Subscription), DisplayField = nameof(Subscription.AccountNo), OnDelete = RelationDelete.Cascade)]
    public int SubscriptionNo { get; set; }

    [Field("date"), Caption("Date")]
    public DateOnly Date { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);

    [Field("metric"), Caption("Metric")]
    public UsageMetric Metric { get; set; } = UsageMetric.ApiCalls;

    [Field("quantity"), Caption("Quantity")]
    public decimal Quantity { get; set; }

    [Field("billed"), Caption("Billed")]
    public bool Billed { get; set; }

    public override void OnInsert()
    {
        TestField(SubscriptionNo, nameof(SubscriptionNo));
        if (Quantity <= 0) throw new FieldValidationException(nameof(Quantity), T("The quantity must be positive."));
    }
}

/// <summary>Una factura de la suscripción para un periodo. La crea el job de facturación.</summary>
[Table("subscription_invoice"), Caption("Subscription Invoice")]
public class SubscriptionInvoice : TableEntity
{
    [Key, AutoIncrement]
    [Field("no"), Caption("No.")]
    public int No { get; set; }

    [Field("subscription_no"), Caption("Subscription No.")]
    [TableRelation(typeof(Subscription), DisplayField = nameof(Subscription.AccountNo))]
    public int SubscriptionNo { get; set; }

    [MaxLength(20)]
    [Field("account_no"), Caption("Account No.")]
    [TableRelation(typeof(Account), DisplayField = nameof(Account.Name))]
    public string AccountNo { get; set; } = string.Empty;

    [Field("date"), Caption("Date")]
    public DateOnly Date { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);

    [Field("period_start"), Caption("Period Start")]
    public DateOnly PeriodStart { get; set; }

    [Field("period_end"), Caption("Period End")]
    public DateOnly PeriodEnd { get; set; }

    [Field("subscription_amount"), Caption("Subscription")]
    public decimal SubscriptionAmount { get; set; }

    [Field("usage_amount"), Caption("Usage")]
    public decimal UsageAmount { get; set; }

    [Field("amount"), Caption("Amount")]
    public decimal Amount { get; set; }

    [Field("status"), Caption("Status")]
    public InvoiceStatus Status { get; set; } = InvoiceStatus.Issued;

    [Field("due_date"), Caption("Due Date")]
    public DateOnly DueDate { get; set; }

    [Field("paid_on"), Caption("Paid On")]
    public DateOnly? PaidOn { get; set; }

    [MaxLength(100)]
    [Field("account_name"), Caption("Account Name")]
    [FlowField(FlowMethod.Lookup, typeof(Account), nameof(Account.Name))]
    [FlowFilter(nameof(Account.No), Field = nameof(AccountNo))]
    public string? AccountName { get; set; }

    public override void OnModify()
    {
        if (Status == InvoiceStatus.Paid) PaidOn ??= DateOnly.FromDateTime(DateTime.UtcNow);
    }
}
