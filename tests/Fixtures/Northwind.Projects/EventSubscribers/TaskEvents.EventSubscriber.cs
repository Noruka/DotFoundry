using DotFoundry.Dialogs;
using DotFoundry.Events;
using DotFoundry.Notifications;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Projects;

public class TaskEvents
{
    /// <summary>Two tasks cannot depend on each other in both directions.</summary>
    [EventSubscriber<TaskDependency>(TableEvent.OnBeforeInsert)]
    public void CheckDependency(TaskDependency dependency, IDataContext data)
    {
        if (data.Query<TaskDependency>().Any(d => d.FromTaskNo == dependency.ToTaskNo && d.ToTaskNo == dependency.FromTaskNo))
            throw new PlatformException(T("The two tasks already depend on each other the other way round."));
    }

    /// <summary>A task blocked by an unfinished task cannot start (checked when the state is accepted on the card).</summary>
    [EventSubscriber<ProjectTask>(TableEvent.OnAfterValidate, Field = nameof(ProjectTask.State))]
    public void RespectBlockers(ProjectTask task, IDataContext data)
    {
        if (task.State == TaskState.ToDo) return;
        var from = data.Query<TaskDependency>().Where(d => d.ToTaskNo == task.No && d.Kind != DependencyKind.StartToStart).Select(d => d.FromTaskNo).ToList();
        var blockers = data.Query<ProjectTask>().Count(t => from.Contains(t.No) && t.State != TaskState.Done);
        if (blockers > 0)
            throw new FieldValidationException(nameof(ProjectTask.State), T("{0} task(s) must be finished first.", blockers));
    }

    /// <summary>
    /// Estimating a project's tasks above its budget shows a notice on the page, which stops nothing: it offers to open the
    /// project or raise its budget to the estimates, and the user can choose not to see it again. Back under the budget,
    /// the notice goes away.
    /// </summary>
    [EventSubscriber<ProjectTask>(TableEvent.OnAfterValidate, Field = nameof(ProjectTask.EstimateHours))]
    public void WarnOverBudget(ProjectTask task, IDataContext data)
    {
        var project = data.Query<Project>().FirstOrDefault(p => p.Code == task.ProjectCode);
        if (project is null || project.BudgetHours <= 0) return;
        var estimates = data.Query<ProjectTask>().Where(t => t.ProjectCode == task.ProjectCode && t.No != task.No).Sum(t => t.EstimateHours) + task.EstimateHours;
        if (estimates <= project.BudgetHours)
        {
            Dialog.Recall(RaiseBudgetToEstimates.NoticeId);
            return;
        }
        Dialog.Notify(new PageNotification(T("The estimates of {0} add up to {1:N0} h, over its budget of {2:N0} h.", project.Name, estimates, project.BudgetHours))
            {
                Id = RaiseBudgetToEstimates.NoticeId,
                Record = project,
            }
            .WithAction(NotificationAction.ShowRecord(T("Open project")))
            .WithAction(NotificationAction.Run<RaiseBudgetToEstimates>(T("Raise the budget"))));
    }

    /// <summary>Logging hours on a task that has not started moves it to "In progress": someone is already working on it.</summary>
    [EventSubscriber<TimeEntry>(TableEvent.OnAfterInsert)]
    public void ReopenOnTime(TimeEntry entry, IDataContext data)
    {
        if (entry.TaskNo is null) return;
        var task = data.Query<ProjectTask>().FirstOrDefault(t => t.No == entry.TaskNo);
        if (task is { State: TaskState.ToDo }) task.MoveTo(TaskState.InProgress);
    }

    /// <summary>When the last open task is finished, the active project moves to closing review (a note in its description).</summary>
    [EventSubscriber]
    public void LastTaskDone(TaskCompleted completed, IDataContext data)
    {
        var open = data.Query<ProjectTask>().Count(t => t.ProjectCode == completed.ProjectCode && t.State != TaskState.Done && t.No != completed.TaskNo);
        if (open > 0) return;
        var project = data.Query<Project>().FirstOrDefault(p => p.Code == completed.ProjectCode);
        if (project is { Status: ProjectStatus.Active })
            project.Description = (project.Description + "\n\n> All tasks are done: ready to close.").Trim();
    }
}
