using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>
/// A comment on a customer: the sample of an auto-increment field (<see cref="EntryNo"/>, the key, numbered by
/// PostgreSQL) and of inline insertion (both pages below use <c>DelayedInsert</c>: "New" adds a line in the grid
/// instead of opening a card).
/// </summary>
[Table("customer_comment"), Caption("Customer Comment")]
public class CustomerComment : TableEntity
{
    [Key, AutoIncrement]
    [Field("entry_no"), Caption("Entry No.")]
    public int EntryNo { get; set; }

    [MaxLength(20)]
    [Field("customer_no"), Caption("Customer No.")]
    [TableRelation(typeof(Customer), DisplayField = nameof(Customer.Name), OnDelete = RelationDelete.Cascade)]
    public string CustomerNo { get; set; } = string.Empty;

    [Field("date"), Caption("Date")]
    public DateOnly Date { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);

    [MaxLength(250)]
    [Field("comment"), Caption("Comment")]
    public string Comment { get; set; } = string.Empty;

    public override void OnInsert()
    {
        TestField(CustomerNo, nameof(CustomerNo));
        TestField(Comment, nameof(Comment));
    }
}
