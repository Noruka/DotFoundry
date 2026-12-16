using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

[Caption("Open opportunities")]
public class OpenOpportunitiesCue : CueWidget<Opportunity>
{
    protected override void Build(CueBuilder<Opportunity> cue) => cue
        .Where(o => o.Closed, FilterOperator.IsFalse).Icon(Icon.Funnel).Description("In the pipeline").OpensPage<OpportunityList>();
}
