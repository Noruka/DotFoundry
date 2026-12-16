using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

[Caption("Won by month")]
public class WonByMonthChart : ChartWidget<Opportunity>
{
    protected override void Build(ChartBuilder<Opportunity> chart) => chart
        .Where(o => o.Stage, FilterOperator.Equals, OpportunityStage.Won)
        .GroupBy(o => o.ClosedOn, DatePeriod.Month).Sum(o => o.Amount).Format("N0").Kind(ChartKind.Bar).Icon(Icon.ChartColumn).OpensPage<OpportunityList>();
}
