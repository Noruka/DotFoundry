using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

[Caption("Upcoming tasks")]
public class UpcomingTasksList : ListWidget<ProjectTask>
{
    protected override void Build(ListWidgetBuilder<ProjectTask> list)
    {
        list.Where(t => t.State, "<>Done");
        list.Column(t => t.Title);
        list.Column(t => t.Assignee);
        list.Column(t => t.DueDate);
        list.OrderBy(t => t.DueDate).Take(8);
    }
}
