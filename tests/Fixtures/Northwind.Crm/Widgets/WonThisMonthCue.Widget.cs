using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

[Caption("Won this month")]
public class WonThisMonthCue : CueWidget<Opportunity>
{
    protected override void Build(CueBuilder<Opportunity> cue) => cue
        .Where(o => o.Stage, FilterOperator.Equals, OpportunityStage.Won)
        .Period(o => o.ClosedOn, DatePeriod.Month).Compare()
        .Sum(o => o.Amount).Format("N0").Icon(Icon.Trophy).Description("Closed won").OpensPage<OpportunityList>();
}
