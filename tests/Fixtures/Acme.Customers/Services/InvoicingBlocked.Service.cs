namespace Acme.Customers;

public sealed class InvoicingBlocked : ICustomerStatusPolicy
{
    public bool CanInvoice => false;
}
