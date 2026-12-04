using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

[Profile("NW SALES", Caption = "Sales representative"), Caption("Sales Representative")]
public class SalesRepRoleCenter : RoleCenter
{
    protected override void Build(RoleCenterBuilder roleCenter)
    {
        roleCenter.Widget<OpenOpportunitiesCue>();
        roleCenter.Widget<WeightedPipelineCue>();
        roleCenter.Widget<WonThisMonthCue>();
        roleCenter.Widget<OverdueOpportunitiesCue>();
        roleCenter.Widget<PipelineByStageChart>().Size(6, 7);
        roleCenter.Widget<ClosingSoonList>().Size(6, 7);
        roleCenter.Widget<ActivitiesThisWeekList>().Size(6, 6);
        roleCenter.Widget<AccountsByIndustryChart>().Size(3, 6);
        roleCenter.Widget<CrmLinks>().Size(3, 6);
        roleCenter.Widget<WonByMonthChart>().Size(12, 7);
    }
}
