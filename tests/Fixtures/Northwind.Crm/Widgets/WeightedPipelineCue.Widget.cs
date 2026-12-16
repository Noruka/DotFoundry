using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

[Caption("Weighted pipeline")]
public class WeightedPipelineCue : CueWidget<Opportunity>
{
    protected override void Build(CueBuilder<Opportunity> cue) => cue
        .Where(o => o.Closed, FilterOperator.IsFalse).Sum(o => o.WeightedAmount).Format("N0").Icon(Icon.Scale).Description("Amount × probability").OpensPage<OpportunityList>();
}
