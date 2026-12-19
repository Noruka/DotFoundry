using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Crm;

/// <summary>
/// A sales opportunity. Validating the stage resets the probability, and the weighted amount is recalculated in
/// <see cref="OnValidate"/>; winning or losing closes it (page actions and the <see cref="OpportunityWon"/> integration event).
/// </summary>
[Table("opportunity"), Caption("Opportunity")]
public class Opportunity : TableEntity, ITableRelations<Opportunity>, IComputedFields<Opportunity>
{
    // Only contacts of the opportunity's account: the dropdown filters them and saving another one fails.
    public static void Relations(RelationBuilder<Opportunity> r)
        => r.Field(x => x.ContactNo).To<Contact>().Where((x, c) => c.AccountNo == x.AccountNo)
            .Display(c => c.Name).OnDelete(RelationDelete.SetNull);

    [Key, MaxLength(20)]
    [Field("no"), Caption("No.")]
    [NumberSeries(typeof(CrmSetup), nameof(CrmSetup.OpportunityNos))]
    public string No { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("title"), Caption("Title")]
    public string Title { get; set; } = string.Empty;

    [MaxLength(20)]
    [Field("account_no"), Caption("Account No.")]
    [TableRelation(typeof(Account), DisplayField = nameof(Account.Name))]
    public string AccountNo { get; set; } = string.Empty;

    [Field("contact_no"), Caption("Contact No.")]
    public int? ContactNo { get; set; }

    [Field("stage"), Caption("Stage")]
    public OpportunityStage Stage { get; set; } = OpportunityStage.Lead;

    [Field("amount"), Caption("Amount")]
    public decimal Amount { get; set; }

    [Field("probability"), Caption("Probability %")]
    public int Probability { get; set; } = 10;

    [Field("weighted_amount"), Caption("Weighted Amount")]
    public decimal WeightedAmount { get; set; }

    [Field("expected_close"), Caption("Expected Close")]
    public DateOnly? ExpectedClose { get; set; }

    [Field("closed"), Caption("Closed")]
    public bool Closed { get; set; }

    [Field("closed_on"), Caption("Closed On")]
    public DateOnly? ClosedOn { get; set; }

    /// <summary>Whether it is still open past its expected close (shown in red; in a query, <c>ExpectedClose "..t-1D"</c>).</summary>
    public bool IsOverdue(DateOnly today) => !Closed && ExpectedClose < today;

    /// <summary>Flag formerly set by a daily job; <c>[Obsoleted(Removed)]</c> drops the column.</summary>
    [Field("overdue"), Obsoleted(ObsoleteState.Removed, "Filter ExpectedClose with ..t-1D.")]
    public bool OverdueColumn { get; set; }

    [MaxLength(80)]
    [Field("owner"), Caption("Owner")]
    public string? Owner { get; set; }

    [MaxLength(100)]
    [Field("account_name"), Caption("Account Name")]
    [Computed]
    public string? AccountName { get; set; }

    [Field("activity_count"), Caption("Activities")]
    [Computed]
    public int ActivityCount { get; set; }

    /// <summary>Default probability for each stage.</summary>
    public static int DefaultProbability(OpportunityStage stage) => stage switch
    {
        OpportunityStage.Lead => 10,
        OpportunityStage.Qualified => 25,
        OpportunityStage.Proposal => 50,
        OpportunityStage.Negotiation => 75,
        OpportunityStage.Won => 100,
        _ => 0,
    };

    /// <summary>Moves the opportunity to a stage and keeps probability, closing and weighted amount consistent.</summary>
    public void MoveTo(OpportunityStage stage, DateOnly today)
    {
        Stage = stage;
        Probability = DefaultProbability(stage);
        Closed = stage is OpportunityStage.Won or OpportunityStage.Lost;
        ClosedOn = Closed ? today : null;
        Recalculate();
    }

    public void Recalculate() => WeightedAmount = Math.Round(Amount * Probability / 100m, 2);

    public override void OnInsert()
    {
        TestField(No);
        TestField(AccountNo);
        Recalculate();
    }

    public override void OnModify() => Recalculate();

    public override void OnValidate(string fieldName)
    {
        switch (fieldName)
        {
            case nameof(Amount) when Amount < 0:
                throw new FieldValidationException(nameof(Amount), T("The amount cannot be negative."));
            case nameof(Probability) when Probability is < 0 or > 100:
                throw new FieldValidationException(nameof(Probability), T("The probability goes from 0 to 100."));
            case nameof(Stage):
                MoveTo(Stage, DateOnly.FromDateTime(DateTime.UtcNow));
                break;
        }
        Recalculate();
    }

    public static void Computed(ComputedBuilder<Opportunity> c)
    {
        c.Field(x => x.AccountName).Lookup<Account>(a => a.Name, (x, a) => a.No == x.AccountNo);
        c.Field(x => x.ActivityCount).Count<Activity>((x, a) => a.OpportunityNo == x.No);
    }
}
