using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

/// <summary>
/// Tasks on a Gantt chart: from start to due date, with progress and the dependencies from <see cref="TaskDependency"/>.
/// Moving or stretching a bar changes the dates; dragging from one bar to another creates the dependency.
/// </summary>
[Page(UsageCategory.ReportsAndAnalysis), Caption("Project Plan")]
public class ProjectGantt : GanttPage<ProjectTask>
{
    protected override void Build(GanttBuilder<ProjectTask> gantt)
    {
        gantt.Start(t => t.StartDate).End(t => t.DueDate).Progress(t => t.PercentComplete);
        gantt.Title(t => t.Title).Color(t => t.State);
        gantt.Field(t => t.ProjectCode);
        gantt.Field(t => t.Assignee);
        gantt.Links<TaskDependency>(d => d.FromTaskNo, d => d.ToTaskNo);
        gantt.Scale(GanttScale.Week).Editable(dates: true, links: true);
        gantt.OrderBy(t => t.StartDate);
        gantt.CardPage<TaskCard>();
        gantt.FactBox<ProjectFiguresFactBox>().Link<Project>(p => p.Code, t => t.ProjectCode);
    }
}
