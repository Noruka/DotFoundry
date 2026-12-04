using DotFoundry.Events;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Acme.Customers;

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
