using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Acme.Customers;

/// <summary>
/// A table as a developer would write it: a C# class with attributes; EF Core and the UI come from it.
/// </summary>
// The list for the "…" of a relation to customers (LookupPage): the main one, not the infinite-scroll one.
[Table("customer", LookupPage = typeof(CustomerList)), Caption("Customer")]
public class Customer : TableEntity, IComputedFields<Customer>
{
    // Field properties: the table validates length, blank, limits and decimals on every path.
    [Key, MaxLength(20), NotBlank]
    [Field("no"), Caption("No.")]
    public string No { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    // Default value of a new row: a C# initializer, not an Init hook.
    [DecimalPlaces(2, 2)]
    [Field("credit_limit"), Caption("Credit Limit")]
    public decimal CreditLimit { get; set; } = 1000m;

    [Field("blocked"), Caption("Blocked")]
    public bool Blocked { get; set; }

    [MaxLength(80)]
    [Field("email"), Caption("E-Mail")]
    public string? Email { get; set; }

    [Field("kind"), Caption("Kind")]
    public CustomerKind Kind { get; set; } = CustomerKind.Company;

    [Field("customer_since"), Caption("Customer Since")]
    public DateOnly? CustomerSince { get; set; }

    [Field("last_contact_at"), Caption("Last Contact")]
    public DateTimeOffset? LastContactAt { get; set; }

    // ---- Sample fields for the Blueprint controls: each one renders with a different control ----

    [Field("status"), Caption("Status")]
    public CustomerStatus Status { get; set; } = CustomerStatus.Active;

    [Field("priority"), Caption("Priority")]
    public CustomerPriority Priority { get; set; } = CustomerPriority.Normal;

    [Field("channels"), Caption("Contact Channels")]
    public ContactChannel Channels { get; set; } = ContactChannel.Email;

    [Field("newsletter"), Caption("Newsletter")]
    public bool Newsletter { get; set; }

    [MaxLength(20)]
    [Field("phone"), Caption("Phone")]
    public string? Phone { get; set; }

    [MaxLength(120)]
    [Field("website"), Caption("Website")]
    public string? Website { get; set; }

    [Field("opening_time"), Caption("Opening Time")]
    public TimeOnly? OpeningTime { get; set; }

    [Field("rating"), Caption("Rating")]
    public int Rating { get; set; }

    [DecimalPlaces(0, 1), MinValue(0), MaxValue(50)]
    [Field("discount_pct"), Caption("Discount %")]
    public decimal DiscountPct { get; set; }

    [BlankZero]
    [Field("monthly_orders"), Caption("Monthly Orders")]
    public int MonthlyOrders { get; set; }

    [Field("satisfaction"), Caption("Satisfaction")]
    public int Satisfaction { get; set; } = 50;

    [MaxLength(200)]
    [Field("tags"), Caption("Tags")]
    public string? Tags { get; set; }

    [MaxLength(9)]
    [Field("color"), Caption("Color")]
    public string? Color { get; set; }

    [Field("notes"), Caption("Notes")]
    public string? Notes { get; set; }

    [Field("logo"), Caption("Logo")]
    public byte[]? Logo { get; set; }

    // FlowFields: there is no column; each one is a subquery over the customer's invoices that travels in the same
    // query that loads the rows of the list or the card.
    [Field("balance"), Caption("Balance")]
    [FlowField(FlowMethod.Sum, typeof(SalesInvoice), nameof(SalesInvoice.Amount))]
    [FlowFilter(nameof(SalesInvoice.CustomerNo), Field = nameof(No))]
    public decimal Balance { get; set; }

    [Field("open_amount"), Caption("Open Amount")]
    [FlowField(FlowMethod.Sum, typeof(SalesInvoice), nameof(SalesInvoice.Amount))]
    [FlowFilter(nameof(SalesInvoice.CustomerNo), Field = nameof(No))]
    [FlowFilter(nameof(SalesInvoice.Open), Const = true)]
    public decimal OpenAmount { get; set; }

    [Field("invoice_count"), Caption("Invoices")]
    [FlowField(FlowMethod.Count, typeof(SalesInvoice))]
    [FlowFilter(nameof(SalesInvoice.CustomerNo), Field = nameof(No))]
    public int InvoiceCount { get; set; }

    [Field("last_invoice_date"), Caption("Last Invoice")]
    [FlowField(FlowMethod.Max, typeof(SalesInvoice), nameof(SalesInvoice.PostingDate))]
    [FlowFilter(nameof(SalesInvoice.CustomerNo), Field = nameof(No))]
    public DateOnly? LastInvoiceDate { get; set; }

    // Computed fields: no column, with their calculation in Computed. The Sql one goes in the same query and can be
    // sorted and filtered; the Value one is calculated in memory from the row read (also from the balance, which
    // already arrives calculated).
    [Computed, Caption("Available Credit")]
    public decimal AvailableCredit { get; private set; }

    [Computed, Caption("Credit Used %")]
    public decimal CreditUsedPct { get; private set; }

    public static void Computed(ComputedBuilder<Customer> c)
    {
        c.Field(x => x.AvailableCredit).Sql(x => x.CreditLimit - x.Balance);
        c.Field(x => x.CreditUsedPct).Value(x => x.CreditLimit == 0 ? 0 : Math.Round(x.Balance / x.CreditLimit * 100, 1));
    }

    public override void OnInsert()
    {
        TestField(No, nameof(No));
    }

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(CreditLimit) && CreditLimit < 0)
            throw new FieldValidationException(nameof(CreditLimit), T("The credit limit cannot be negative."));
        if (fieldName == nameof(DiscountPct) && DiscountPct is < 0 or > 50)
            throw new FieldValidationException(nameof(DiscountPct), T("The discount must be between 0 and 50%."));
    }
}
