using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Subscriptions;

[Caption("Active subscriptions")]
public class ActiveSubscriptionsCue : CueWidget<Subscription>
{
    protected override void Build(CueBuilder<Subscription> cue) => cue
        .Where(s => s.Status, FilterOperator.Equals, SubscriptionStatus.Active).Icon(Icon.Repeat).Description("Paying customers").OpensPage<SubscriptionList>();
}
