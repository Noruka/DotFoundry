using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Subscriptions;

[Caption("Trials")]
public class TrialsCue : CueWidget<Subscription>
{
    protected override void Build(CueBuilder<Subscription> cue) => cue
        .Where(s => s.Status, FilterOperator.Equals, SubscriptionStatus.Trial).Icon(Icon.Sparkles).Description("Trying the product").OpensPage<SubscriptionList>();
}
