using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>The relationships as a plain list, to view and edit them in a grid.</summary>
[Page(UsageCategory.Lists), Caption("Customer Links")]
public class CustomerLinkList : ListPage<CustomerLink>
{
    protected override void Build(ListBuilder<CustomerLink> list)
    {
        list.Column(l => l.FromNo).Width(160);
        list.Column(l => l.ToNo).Width(160);
        list.Column(l => l.Kind).Control(FieldControl.Badge).Width(120);
        list.Column(l => l.Description);
        list.CardPage<CustomerLinkCard>();
        list.OrderBy(l => l.FromNo);
        list.Paging(PagingMode.Pages, 20);
    }
}
