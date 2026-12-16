using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

[Caption("Latest customers")]
public class LatestCustomersList : ListWidget<Customer>
{
    protected override void Build(ListWidgetBuilder<Customer> list)
    {
        list.Column(c => c.No);
        list.Column(c => c.Name);
        list.Column(c => c.CreditLimit).Format("N0");
        list.OrderBy(c => c.SystemCreatedAt, descending: true);
        list.Take(6);
        list.Icon(Icon.UserRound).OpensPage<CustomerList>();
    }
}
