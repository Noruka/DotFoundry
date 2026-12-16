using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

[Caption("Pipeline by stage")]
public class PipelineByStageChart : ChartWidget<Opportunity>
{
    protected override void Build(ChartBuilder<Opportunity> chart) => chart
        .Where(o => o.Closed, FilterOperator.IsFalse).GroupBy(o => o.Stage).Sum(o => o.Amount).Format("N0").Kind(ChartKind.Bar).Icon(Icon.ChartColumn).OpensPage<OpportunityList>();
}
