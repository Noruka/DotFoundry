using DotFoundry.Events;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

[Page(UsageCategory.Lists), Caption("Tasks")]
public class TaskList : ListPage<ProjectTask>
{
    protected override void Build(ListBuilder<ProjectTask> list)
    {
        list.Column(t => t.No).Width(80);
        list.Column(t => t.Title);
        list.Column(t => t.ProjectName);
        list.Column(t => t.State).Control(FieldControl.Badge).Width(130);
        list.Column(t => t.Priority).Width(110);
        list.Column(t => t.Assignee);
        list.Column(t => t.DueDate).Style<ProjectTask>(t => t.IsOverdue(DateOnly.FromDateTime(DateTime.UtcNow)) ? FieldStyle.Unfavorable : FieldStyle.Standard);
        list.Column(t => t.PercentComplete).Control(FieldControl.Progress).Width(120);
        list.Column(t => t.BlockedBy).Width(110);
        list.FilterField(t => t.Labels);
        list.View("Open", v => v.Where(t => t.State, "<>Done"));
        list.View("Overdue", v => v.Where(t => t.State, "<>Done").Where(t => t.DueDate, "..t-1D"));
        list.View("Due this week", v => v.Where(t => t.State, "<>Done").Where(t => t.DueDate, "-CW..CW"));
        list.CardPage<TaskCard>();
        list.OrderBy(t => t.DueDate);
        list.Paging(PagingMode.Pages, 50);
    }

    [PageAction("Start", Icon = Icon.Play, Promoted = true, Permission = "Modify")]
    public void Start(IQueryable<ProjectTask> selected)
    {
        foreach (var task in selected.Where(t => t.State == TaskState.ToDo)) task.MoveTo(TaskState.InProgress);
    }

    [PageAction("Done", Icon = Icon.Check, Promoted = true, Permission = "Modify")]
    public async Task Done(IQueryable<ProjectTask> selected, ActionContext<ProjectTask> context, IEventPublisher events)
    {
        foreach (var task in selected.Where(t => t.State != TaskState.Done).ToList())
        {
            task.MoveTo(TaskState.Done);
            await events.PublishAsync(new TaskCompleted(task.No, task.ProjectCode), context.CancellationToken);
        }
    }
}
