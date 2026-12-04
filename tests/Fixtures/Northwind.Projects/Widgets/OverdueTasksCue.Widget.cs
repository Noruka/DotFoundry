using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

[Caption("Overdue tasks")]
public class OverdueTasksCue : CueWidget<ProjectTask>
{
    protected override void Build(CueBuilder<ProjectTask> cue) => cue
        .Where(t => t.State, "<>Done").Where(t => t.DueDate, "<t").Icon("alarm-clock").Description("Past their due date").OpensPage<TaskList>();
}
