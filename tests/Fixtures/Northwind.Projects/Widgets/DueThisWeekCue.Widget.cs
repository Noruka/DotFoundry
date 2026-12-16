using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

[Caption("Due this week")]
public class DueThisWeekCue : CueWidget<ProjectTask>
{
    protected override void Build(CueBuilder<ProjectTask> cue) => cue
        .Where(t => t.State, "<>Done").Where(t => t.DueDate, "-CW..CW")
        .Icon(Icon.CalendarClock).Description("Open tasks").OpensPage<TaskList>();
}
