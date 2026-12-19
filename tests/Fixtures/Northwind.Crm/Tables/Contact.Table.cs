using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Crm;

/// <summary>Contact person. Numbered by PostgreSQL (<c>[AutoIncrement]</c>); may have no account (a standalone lead).</summary>
[Table("contact"), Caption("Contact")]
public class Contact : TableEntity, IComputedFields<Contact>
{
    [Key, AutoIncrement]
    [Field("no"), Caption("No.")]
    public int No { get; set; }

    [MaxLength(100)]
    [Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(20)]
    [Field("account_no"), Caption("Account No.")]
    [TableRelation(typeof(Account), DisplayField = nameof(Account.Name), OnDelete = RelationDelete.SetNull)]
    public string? AccountNo { get; set; }

    [MaxLength(60)]
    [Field("job_title"), Caption("Job Title")]
    public string? JobTitle { get; set; }

    [MaxLength(80)]
    [Field("email"), Caption("E-Mail")]
    public string? Email { get; set; }

    [MaxLength(30)]
    [Field("phone"), Caption("Phone")]
    public string? Phone { get; set; }

    [Field("decision_maker"), Caption("Decision Maker")]
    public bool DecisionMaker { get; set; }

    [Field("opted_out"), Caption("Opted Out")]
    public bool OptedOut { get; set; }

    [MaxLength(100)]
    [Field("account_name"), Caption("Account Name")]
    [Computed]
    public string? AccountName { get; set; }

    public override void OnInsert() => TestField(Name);

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(Email) && Email is { Length: > 0 } && !Email.Contains('@'))
            throw new FieldValidationException(nameof(Email), T("That does not look like an e-mail address."));
    }

    public static void Computed(ComputedBuilder<Contact> c)
    {
        c.Field(x => x.AccountName).Lookup<Account>(a => a.Name, (x, a) => a.No == x.AccountNo);
    }
}
