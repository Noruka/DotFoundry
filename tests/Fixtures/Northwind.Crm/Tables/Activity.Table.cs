using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace Northwind.Crm;

/// <summary>An activity (call, meeting, task...) on an account and, optionally, an opportunity. Created inline.</summary>
[Table("activity"), Caption("Activity")]
public class Activity : TableEntity
{
    [Key, AutoIncrement]
    [Field("entry_no"), Caption("Entry No.")]
    public int EntryNo { get; set; }

    [MaxLength(20)]
    [Field("account_no"), Caption("Account No.")]
    [TableRelation(typeof(Account), DisplayField = nameof(Account.Name), OnDelete = RelationDelete.Cascade)]
    public string AccountNo { get; set; } = string.Empty;

    [MaxLength(20)]
    [Field("opportunity_no"), Caption("Opportunity No.")]
    [TableRelation(typeof(Opportunity), DisplayField = nameof(Opportunity.Title), OnDelete = RelationDelete.SetNull)]
    public string? OpportunityNo { get; set; }

    [Field("type"), Caption("Type")]
    public ActivityType Type { get; set; } = ActivityType.Call;

    [Field("related_type"), Caption("Related To")]
    public ActivityRelatedType RelatedType { get; set; }

    // Conditional relation: depending on RelatedType, an account or an open opportunity; with None, nothing (no dropdown
    // and no check). Not a foreign key: the platform checks it on validate and on save.
    [MaxLength(20)]
    [Field("related_no"), Caption("Related No.")]
    [TableRelation(typeof(Account), DisplayField = nameof(Account.Name), When = "RelatedType=Account")]
    [TableRelation(typeof(Opportunity), DisplayField = nameof(Opportunity.Title), When = "RelatedType=Opportunity", Filter = "Closed=No")]
    public string? RelatedNo { get; set; }

    [MaxLength(120)]
    [Field("subject"), Caption("Subject")]
    public string Subject { get; set; } = string.Empty;

    [Field("date"), Caption("Date")]
    public DateOnly Date { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);

    [Field("done"), Caption("Done")]
    public bool Done { get; set; }

    [MaxLength(80)]
    [Field("owner"), Caption("Owner")]
    public string? Owner { get; set; }

    [MaxLength(100)]
    [Field("account_name"), Caption("Account Name")]
    [FlowField(FlowMethod.Lookup, typeof(Account), nameof(Account.Name))]
    [FlowFilter(nameof(Account.No), Field = nameof(AccountNo))]
    public string? AccountName { get; set; }

    public override void OnInsert()
    {
        TestField(AccountNo, nameof(AccountNo));
        TestField(Subject, nameof(Subject));
    }
}
