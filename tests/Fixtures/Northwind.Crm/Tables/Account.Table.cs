using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Crm;

/// <summary>
/// An account (customer or prospect company). The parent account (<see cref="ParentNo"/>) is a relation to the same
/// table, rendered as a tree by the hierarchy diagram. The pipeline totals are FlowFields over the opportunities.
/// </summary>
[Table("account"), Caption("Account")]
public class Account : TableEntity, IComputedFields<Account>
{
    /// <summary>Numbered by the CRM setup's "Account Nos." series (or typed, if the series allows it).</summary>
    [Key, MaxLength(20)]
    [Field("no"), Caption("No.")]
    [NumberSeries(typeof(CrmSetup), nameof(CrmSetup.AccountNos))]
    public string No { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [Field("type"), Caption("Type")]
    public AccountType Type { get; set; } = AccountType.Prospect;

    [Field("industry"), Caption("Industry")]
    public Industry Industry { get; set; } = Industry.Other;

    [MaxLength(20)]
    [Field("parent_no"), Caption("Parent Account")]
    [TableRelation(typeof(Account), DisplayField = nameof(Name), OnDelete = RelationDelete.SetNull)]
    public string? ParentNo { get; set; }

    [MaxLength(80)]
    [Field("email"), Caption("E-Mail")]
    public string? Email { get; set; }

    [MaxLength(30)]
    [Field("phone"), Caption("Phone")]
    public string? Phone { get; set; }

    [MaxLength(120)]
    [Field("website"), Caption("Website")]
    public string? Website { get; set; }

    [MaxLength(60)]
    [Field("city"), Caption("City")]
    public string? City { get; set; }

    [MaxLength(2)]
    [Field("country"), Caption("Country")]
    public string? Country { get; set; }

    [MaxLength(80)]
    [Field("owner"), Caption("Account Owner")]
    public string? Owner { get; set; }

    [Field("employees"), Caption("Employees")]
    public int Employees { get; set; }

    /// <summary>
    /// Free-form attributes from another system (a JSON field, <c>jsonb</c> column), filterable by key in the URL
    /// (<c>?Attributes/segment=SMB</c>), in code and in the API (<c>$filter=attributes/segment eq 'SMB'</c>).
    /// </summary>
    [Field("attributes"), Caption("Attributes")]
    public System.Text.Json.JsonDocument? Attributes { get; set; }

    [Field("annual_revenue"), Caption("Annual Revenue")]
    public decimal AnnualRevenue { get; set; }

    [Field("rating"), Caption("Rating")]
    public int Rating { get; set; }

    [MaxLength(200)]
    [Field("tags"), Caption("Tags")]
    public string? Tags { get; set; }

    [Field("notes"), Caption("Notes")]
    public string? Notes { get; set; }

    // ---- FlowFields over opportunities and activities ----

    [Field("open_pipeline"), Caption("Open Pipeline")]
    [Computed]
    public decimal OpenPipeline { get; set; }

    [Field("won_amount"), Caption("Won Amount")]
    [Computed]
    public decimal WonAmount { get; set; }

    [Field("opportunity_count"), Caption("Opportunities")]
    [Computed]
    public int OpportunityCount { get; set; }

    [Field("has_open_opportunities"), Caption("Open Deals")]
    [Computed]
    public bool HasOpenOpportunities { get; set; }

    [Field("average_deal"), Caption("Average Deal")]
    [Computed]
    public decimal? AverageDeal { get; set; }

    [Field("last_activity"), Caption("Last Activity")]
    [Computed]
    public DateOnly? LastActivity { get; set; }

    [MaxLength(100)]
    [Field("parent_name"), Caption("Parent Name")]
    [Computed]
    public string? ParentName { get; set; }

    public override void OnInsert()
    {
        TestField(No);
        TestField(Name);
    }

    public override void OnValidate(string fieldName)
    {
        switch (fieldName)
        {
            case nameof(ParentNo) when ParentNo == No:
                throw new FieldValidationException(nameof(ParentNo), T("An account cannot be its own parent."));
            case nameof(Country) when Country is { Length: > 0 }:
                if (Country.Length != 2 || !Country.All(char.IsLetter))
                    throw new FieldValidationException(nameof(Country), T("Use the two-letter ISO code (ES, FR, US…)."));
                Country = Country.ToUpperInvariant();
                break;
            case nameof(Employees) when Employees < 0:
                throw new FieldValidationException(nameof(Employees), T("The number of employees cannot be negative."));
        }
    }

    public static void Computed(ComputedBuilder<Account> c)
    {
        c.Field(x => x.ParentName).Lookup<Account>(a => a.Name, (x, a) => a.No == x.ParentNo);
        c.Field(x => x.OpenPipeline).Sum<Opportunity>(o => o.Amount, (x, o) => o.AccountNo == x.No && !o.Closed);
        c.Field(x => x.WonAmount).Sum<Opportunity>(o => o.Amount, (x, o) => o.AccountNo == x.No && o.Stage == OpportunityStage.Won);
        c.Field(x => x.OpportunityCount).Count<Opportunity>((x, o) => o.AccountNo == x.No);
        c.Field(x => x.HasOpenOpportunities).Exist<Opportunity>((x, o) => o.AccountNo == x.No && !o.Closed);
        c.Field(x => x.AverageDeal).Average<Opportunity>(o => o.Amount, (x, o) => o.AccountNo == x.No);
        c.Field(x => x.LastActivity).Max<Activity>(a => a.Date, (x, a) => a.AccountNo == x.No);
    }
}
