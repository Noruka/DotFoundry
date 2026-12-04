namespace Acme.Customers;

/// <summary>
/// What each status says about invoicing; invoices check it on insert (<see cref="SalesInvoiceEvents"/>).
/// </summary>
public interface ICustomerStatusPolicy
{
    /// <summary>Whether invoices can be created for a customer in this status.</summary>
    bool CanInvoice { get; }
}
