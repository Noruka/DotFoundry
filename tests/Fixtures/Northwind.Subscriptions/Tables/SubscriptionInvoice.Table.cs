using System.ComponentModel.DataAnnotations;
using Northwind.Crm;
using DotFoundry.Tables;

namespace Northwind.Subscriptions;

/// <summary>A subscription invoice for one period, created by the billing job.</summary>
[Table("subscription_invoice"), Caption("Subscription Invoice")]
public class SubscriptionInvoice : TableEntity, IComputedFields<SubscriptionInvoice>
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
    [Computed]
    public string? AccountName { get; set; }

    public override void OnModify()
    {
        if (Status == InvoiceStatus.Paid) PaidOn ??= DateOnly.FromDateTime(DateTime.UtcNow);
    }

    public static void Computed(ComputedBuilder<SubscriptionInvoice> c)
    {
        c.Field(x => x.AccountName).Lookup<Account>(a => a.Name, (x, a) => a.No == x.AccountNo);
    }
}
