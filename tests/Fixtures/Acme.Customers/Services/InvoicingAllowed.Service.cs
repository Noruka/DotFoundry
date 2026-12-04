namespace Acme.Customers;

public sealed class InvoicingAllowed : ICustomerStatusPolicy
{
    public bool CanInvoice => true;
}
