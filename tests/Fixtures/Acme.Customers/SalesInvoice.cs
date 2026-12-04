using System.ComponentModel.DataAnnotations;
using DotFoundry.Events;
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
public class SalesInvoice : TableEntity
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
    [FlowField(FlowMethod.Lookup, typeof(Customer), nameof(Customer.Name))]
    [FlowFilter(nameof(Customer.No), Field = nameof(CustomerNo))]
    public string? CustomerName { get; set; }

    public override void OnInsert()
    {
        TestField(No, nameof(No));
        TestField(CustomerNo, nameof(CustomerNo));
    }

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(Amount) && Amount < 0)
            throw new FieldValidationException(nameof(Amount), T("The amount cannot be negative."));
    }
}

/// <summary>
/// A new invoice asks its customer's status whether invoicing is allowed: each <see cref="CustomerStatus"/> value
/// provides the behavior (including values other extensions add), not a <c>switch</c> that would need extending.
/// </summary>
public class SalesInvoiceEvents
{
    [EventSubscriber(typeof(SalesInvoice), TableEvent.OnBeforeInsert)]
    public void CheckCustomerStatus(SalesInvoice invoice, IDataContext data, IEnumImplementations implementations)
    {
        var customer = data.Query<Customer>().FirstOrDefault(c => c.No == invoice.CustomerNo);
        if (customer is not null && !implementations.Get<ICustomerStatusPolicy>(customer.Status).CanInvoice)
            throw new FieldValidationException(nameof(SalesInvoice.CustomerNo), T("Customer {0} is {1} and cannot be invoiced.", customer.No, customer.Status.Caption));
    }
}
