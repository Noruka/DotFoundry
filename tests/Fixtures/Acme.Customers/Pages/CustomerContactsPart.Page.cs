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
