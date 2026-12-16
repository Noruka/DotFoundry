using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Subscriptions;

[Caption("MRR by plan")]
public class MrrByPlanChart : ChartWidget<Subscription>
{
    protected override void Build(ChartBuilder<Subscription> chart) => chart.GroupBy(s => s.PlanCode).Sum(s => s.Mrr).Format("N0").Kind(ChartKind.Donut).Icon(Icon.ChartPie).OpensPage<SubscriptionList>();
}
