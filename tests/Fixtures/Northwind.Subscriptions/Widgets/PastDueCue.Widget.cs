using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Subscriptions;

[Caption("Past due")]
public class PastDueCue : CueWidget<Subscription>
{
    protected override void Build(CueBuilder<Subscription> cue) => cue
        .Where(s => s.Status, FilterOperator.Equals, SubscriptionStatus.PastDue).Icon(Icon.TriangleAlert).Description("Unpaid invoices").OpensPage<SubscriptionList>();
}
