using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

[Page, Caption("Project Figures")]
public class ProjectFiguresFactBox : FactBoxPage<Project>
{
    protected override void Build(FactBoxBuilder<Project> factBox)
    {
        factBox.Field(p => p.Status);
        factBox.Field(p => p.Progress).Control(FieldControl.Progress);
        factBox.Field(p => p.TaskCount);
        factBox.Field(p => p.OpenTasks);
        factBox.Field(p => p.HoursLogged).Format("N1");
        factBox.Field(p => p.BudgetHours).Format("N0");
        factBox.Field(p => p.NextDue);
    }
}
