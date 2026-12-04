using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>
/// FactBox with the current customer's credit data (same table as the host page: the current record).
/// </summary>
[Page, Caption("Customer Details")]
public class CustomerDetailsFactBox : FactBoxPage<Customer>
{
    protected override void Build(FactBoxBuilder<Customer> factBox)
    {
        factBox.Field(c => c.Status);                                   // badge with the value's style
        factBox.Field(c => c.Kind);
        factBox.Field(c => c.CreditLimit).Format("N2");
        factBox.Field(c => c.Satisfaction).Control(FieldControl.Progress);
        factBox.Field(c => c.Blocked);
        factBox.Field(c => c.CustomerSince);
        factBox.Field(c => c.LastContactAt);
        factBox.Field(c => c.No).Caption("Barcode").Control(FieldControl.Barcode);   // Code 128 of the customer number
        factBox.Field(c => c.Website).Control(FieldControl.QrCode);
    }
}
