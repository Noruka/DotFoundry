using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>
/// Contacts list subpage: placed on the customer card (content) and in the side pane of the customer list, linked by
/// <c>CustomerNo = Customer.No</c>. A new contact created from it gets that number.
/// </summary>
[Page, Caption("Contacts")]
public class CustomerContactsPart : ListPartPage<CustomerContact>
{
    protected override void Build(ListBuilder<CustomerContact> list)
    {
        list.Column(c => c.Name);
        list.Column(c => c.Email);
        list.Column(c => c.Phone).Width(140);
        list.Column(c => c.Primary).Width(90);
        list.CardPage<CustomerContactCard>();
        list.OrderBy(c => c.Name);
        list.Paging(PagingMode.Pages, 10);
    }
}

[Page, Caption("Customer Contact Card")]
public class CustomerContactCard : CardPage<CustomerContact>
{
    protected override void Build(CardBuilder<CustomerContact> card)
    {
        card.Group("General", g =>
        {
            g.Field(c => c.CustomerNo);
            g.Field(c => c.Name);
            g.Field(c => c.Email);
            g.Field(c => c.Phone);
            g.Field(c => c.Primary);
        });
    }
}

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
