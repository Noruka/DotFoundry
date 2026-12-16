using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

[Caption("Overdue deals")]
public class OverdueOpportunitiesCue : CueWidget<Opportunity>
{
    protected override void Build(CueBuilder<Opportunity> cue) => cue
        .Where(o => o.Closed, FilterOperator.IsFalse).Where(o => o.ExpectedClose, "<t").Icon(Icon.AlarmClock).Description("Past their close date").OpensPage<OpportunityList>();
}
