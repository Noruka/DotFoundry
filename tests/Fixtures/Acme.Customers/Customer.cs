using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Acme.Customers;

/// <summary>Un enumerado se guarda como entero y la UI lo pinta como lista de opciones.</summary>
public enum CustomerKind
{
    Company,
    Person,
    Government,
}

/// <summary>
/// Estado comercial del cliente: un enumerado extensible, así otra extensión
/// le añade valores (Fabrikam añade «Fleet review»). Cada valor lleva el estilo con el que se pinta como insignia y su política
/// de facturación (<c>implements</c>): quien no indica la suya usa <see cref="InvoicingAllowed"/>; un valor de una extensión
/// desinstalada, <see cref="InvoicingBlocked"/>.
/// </summary>
[Implements(typeof(ICustomerStatusPolicy), Default = typeof(InvoicingAllowed), UnknownValue = typeof(InvoicingBlocked))]
public sealed class CustomerStatus : ExtensibleEnum<CustomerStatus>
{
    [Caption("Active"), Style(FieldStyle.Favorable)] public static readonly CustomerStatus Active = Value(0);
    [Caption("On hold"), Style(FieldStyle.Attention)] public static readonly CustomerStatus OnHold = Value(1);
    [Caption("Closed"), Style(FieldStyle.Unfavorable), Implementation(typeof(InvoicingBlocked))] public static readonly CustomerStatus Closed = Value(2);
}

/// <summary>Lo que cada estado dice de la facturación; las facturas lo consultan al insertarse (<see cref="SalesInvoiceEvents"/>).</summary>
public interface ICustomerStatusPolicy
{
    /// <summary>Si se pueden crear facturas a un cliente en este estado.</summary>
    bool CanInvoice { get; }
}

public sealed class InvoicingAllowed : ICustomerStatusPolicy
{
    public bool CanInvoice => true;
}

public sealed class InvoicingBlocked : ICustomerStatusPolicy
{
    public bool CanInvoice => false;
}

public enum CustomerPriority { Low, Normal, High }

/// <summary>Un enumerado [Flags] se guarda como entero y se edita con un selector múltiple.</summary>
[Flags]
public enum ContactChannel
{
    None = 0,
    [Caption("E-mail")] Email = 1,
    Phone = 2,
    Post = 4,
    [Caption("SMS")] Sms = 8,
}

/// <summary>Una tabla como la escribiría un desarrollador: una clase C# con atributos; EF Core y la UI salen de aquí.</summary>
// La lista del «…» de una relación con clientes (LookupPage, 03/12/2026): la principal, no la de desplazamiento infinito.
[Table("customer", LookupPage = typeof(CustomerList)), Caption("Customer")]
public class Customer : TableEntity, IComputedFields<Customer>
{
    // Propiedades de campo (12/11/2026): la tabla valida longitud, vacío, límites y decimales en todo camino.
    [Key, MaxLength(20), NotBlank]
    [Field("no"), Caption("No.")]
    public string No { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    // Valor por defecto de una fila nueva: un inicializador de C#, no un gancho Init.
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

    // ---- Campos de ejemplo de los controles de Blueprint (10/10/2026): cada uno se pinta con un control distinto ----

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

    // Campos calculados: no hay columna; cada uno es una subconsulta sobre las
    // facturas del cliente que viaja en la misma consulta que trae las filas de la lista o la ficha.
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

    // Campos computed (03/12/2026): sin columna, con su cálculo en Computed. El de Sql va en la misma consulta y se ordena y
    // filtra por él; el de Value se calcula en memoria con la fila leída (también con el saldo, que ya llega calculado).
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
