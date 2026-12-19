using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Acme.Customers;

/// <summary>
/// A sales invoice: the sample's "child" table. <c>CustomerNo</c> has <see cref="TableRelationAttribute"/>: the
/// platform creates the foreign key, the card offers a drop-down with search over customers and a number that does
/// not exist is rejected on save.
/// </summary>
// Clicking a customer's balance opens this list filtered by that customer (DrillDownPage).
[Table("sales_invoice", DrillDownPage = typeof(SalesInvoiceList)), Caption("Sales Invoice")]
public class SalesInvoice : TableEntity, IComputedFields<SalesInvoice>
{
    [Key, MaxLength(20)]
    [Field("no"), Caption("No.")]
    public string No { get; set; } = string.Empty;

    // Relation to Customer's primary key; DisplayField is what the drop-down shows next to the number.
    [MaxLength(20)]
    [Field("customer_no"), Caption("Customer No.")]
    [TableRelation(typeof(Customer), DisplayField = nameof(Customer.Name))]
    public string CustomerNo { get; set; } = string.Empty;

    [Field("posting_date"), Caption("Posting Date")]
    public DateOnly PostingDate { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);

    [Field("amount"), Caption("Amount")]
    public decimal Amount { get; set; }

    [Field("open"), Caption("Open")]
    public bool Open { get; set; } = true;

    // A Lookup FlowField: the customer's name, read from its table in the same query that loads the invoice.
    [MaxLength(100)]
    [Field("customer_name"), Caption("Customer Name")]
    [Computed]
    public string? CustomerName { get; set; }

    public override void OnInsert()
    {
        TestField(No);
        TestField(CustomerNo);
    }

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(Amount) && Amount < 0)
            throw new FieldValidationException(nameof(Amount), T("The amount cannot be negative."));
    }

    public static void Computed(ComputedBuilder<SalesInvoice> c)
    {
        c.Field(x => x.CustomerName).Lookup<Customer>(cu => cu.Name, (x, cu) => cu.No == x.CustomerNo);
    }
}
