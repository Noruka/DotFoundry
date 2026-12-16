using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Subscriptions;

[Caption("MRR")]
public class MrrCue : CueWidget<Subscription>
{
    protected override void Build(CueBuilder<Subscription> cue) => cue
        .Sum(s => s.Mrr).Format("N2").Icon(Icon.TrendingUp).Description("Monthly recurring revenue").OpensPage<SubscriptionList>();
}
