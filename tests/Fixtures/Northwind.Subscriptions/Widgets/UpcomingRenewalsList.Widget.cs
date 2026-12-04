using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Subscriptions;

[Caption("Upcoming renewals")]
public class UpcomingRenewalsList : ListWidget<Subscription>
{
    protected override void Build(ListWidgetBuilder<Subscription> list)
    {
        list.Where(s => s.Status, FilterOperator.NotEquals, SubscriptionStatus.Cancelled);
        list.Column(s => s.AccountName);
        list.Column(s => s.PlanName);
        list.Column(s => s.NextBillingDate);
        list.OrderBy(s => s.NextBillingDate).Take(8);
    }
}
