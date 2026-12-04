using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Subscriptions;

/// <summary>Metered usage of a subscription (API calls, storage...), billed above the included amount.</summary>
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
