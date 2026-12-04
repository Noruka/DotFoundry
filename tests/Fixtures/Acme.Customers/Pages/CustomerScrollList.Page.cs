using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>The same list with infinite scrolling (virtualized batches of 50), to compare both paging modes.</summary>
[Page(UsageCategory.Lists), Caption("Customers (scroll)")]
public class CustomerScrollList : ListPage<Customer>
{
    protected override void Build(ListBuilder<Customer> list)
    {
        list.Column(c => c.No).Width(120);
        list.Column(c => c.Name);
        list.Column(c => c.CreditLimit).Format("N2");
        list.Column(c => c.Kind);
        list.CardPage<CustomerCard>();
        list.OrderBy(c => c.Name);
        list.Paging(PagingMode.InfiniteScroll);
    }
}
