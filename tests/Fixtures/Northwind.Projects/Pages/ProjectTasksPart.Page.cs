using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

[Page, Caption("Tasks")]
public class ProjectTasksPart : ListPartPage<ProjectTask>
{
    protected override void Build(ListBuilder<ProjectTask> list)
    {
        list.Column(t => t.No).Width(80);
        list.Column(t => t.Title);
        list.Column(t => t.State).Control(FieldControl.Badge);
        list.Column(t => t.Assignee);
        list.Column(t => t.DueDate);
        list.Column(t => t.PercentComplete).Control(FieldControl.Progress);
        list.CardPage<TaskCard>();
        list.OrderBy(t => t.No);
        list.Paging(PagingMode.Pages, 10);
    }
}
