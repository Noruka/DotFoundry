using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

[Profile("NW PROJECTS", Caption = "Project manager"), Caption("Project Manager")]
public class ProjectManagerRoleCenter : RoleCenter
{
    protected override void Build(RoleCenterBuilder roleCenter)
    {
        roleCenter.Widget<ActiveProjectsCue>();
        roleCenter.Widget<OverdueTasksCue>();
        roleCenter.Widget<DueThisWeekCue>();
        roleCenter.Widget<HoursThisMonthCue>();
        roleCenter.Widget<UpcomingTasksList>().Size(6, 8);
        roleCenter.Widget<TasksByStateChart>().Size(3, 8);
        roleCenter.Widget<HoursByProjectChart>().Size(3, 8);
    }
}
