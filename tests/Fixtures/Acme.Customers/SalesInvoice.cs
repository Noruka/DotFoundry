using System.ComponentModel.DataAnnotations;
using DotFoundry.Events;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Acme.Customers;

/// <summary>
/// Una factura de venta: la tabla «hija» de la muestra. <c>CustomerNo</c> lleva <see cref="TableRelationAttribute"/>:
/// la plataforma crea la clave foránea, la ficha ofrece un desplegable con
/// búsqueda sobre los clientes y un número que no existe se rechaza al guardar.
/// </summary>
// Pulsar el saldo de un cliente abre esta lista filtrada por él (DrillDownPage, 03/12/2026).
[Table("sales_invoice", DrillDownPage = typeof(SalesInvoiceList)), Caption("Sales Invoice")]
public class SalesInvoice : TableEntity
{
    [Key, MaxLength(20)]
    [Field("no"), Caption("No.")]
    public string No { get; set; } = string.Empty;

    // Relación con la clave primaria de Customer; DisplayField es lo que el desplegable muestra junto al número.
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

    // Un campo calculado de tipo Lookup: el nombre del cliente, leído de su tabla en la misma consulta que trae la factura.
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
/// Una factura nueva pregunta al estado de su cliente si admite facturas: el comportamiento lo da cada valor de
/// <see cref="CustomerStatus"/> (también los que añaden otras extensiones), no un <c>switch</c> que habría que ampliar.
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
