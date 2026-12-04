using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Subscriptions;

[Page, Caption("Subscriptions")]
public class AccountSubscriptionsPart : ListPartPage<Subscription>
{
    protected override void Build(ListBuilder<Subscription> list)
    {
        list.Column(s => s.No).Width(90);
        list.Column(s => s.PlanName);
        list.Column(s => s.Status).Control(FieldControl.Badge);
        list.Column(s => s.Seats);
        list.Column(s => s.Mrr).Format("N2");
        list.CardPage<SubscriptionCard>();
        list.OrderBy(s => s.No, descending: true);
        list.Paging(PagingMode.Pages, 10);
    }
}
