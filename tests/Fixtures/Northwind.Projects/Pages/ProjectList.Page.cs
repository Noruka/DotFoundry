using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Projects;

[Page(UsageCategory.Lists), Caption("Projects")]
public class ProjectList : ListPage<Project>
{
    protected override void Build(ListBuilder<Project> list)
    {
        list.Column(p => p.Code).Width(110);
        list.Column(p => p.Name);
        list.Column(p => p.Status).Control(FieldControl.Badge).Width(130);
        list.Column(p => p.Manager);
        list.Column(p => p.Progress).Control(FieldControl.Progress).Width(140);
        list.Column(p => p.OpenTasks).Width(120);
        list.Column(p => p.HoursLogged).Format("N1")
            .Style<Project>(p => p.BudgetHours > 0 && p.HoursLogged > p.BudgetHours ? FieldStyle.Unfavorable : FieldStyle.Standard);
        list.Column(p => p.BudgetHours).Format("N0");
        list.Column(p => p.NextDue);
        list.FilterField(p => p.Client);
        list.CardPage<ProjectCard>();
        list.OrderBy(p => p.Code);
        list.FactBox<ProjectFiguresFactBox>();
    }

    [PageAction("Start", Icon = Icon.Play, Promoted = true, Permission = "Modify")]
    public void Start(IQueryable<Project> selected)
    {
        foreach (var project in selected.Where(p => p.Status == ProjectStatus.Planning || p.Status == ProjectStatus.OnHold))
        {
            project.Status = ProjectStatus.Active;
            project.StartDate ??= DateOnly.FromDateTime(DateTime.UtcNow);
        }
    }

    [PageAction("Put on hold", Icon = Icon.Pause, Group = "Status", Permission = "Modify")]
    public void Hold(IQueryable<Project> selected)
    {
        foreach (var project in selected.Where(p => p.Status == ProjectStatus.Active)) project.Status = ProjectStatus.OnHold;
    }

    [PageAction("Complete", Icon = Icon.Flag, Group = "Status", Confirm = "Complete {count} project(s)? Open tasks block it.", Permission = "Modify")]
    public void Complete(IQueryable<Project> selected, ActionContext<Project> context)
    {
        foreach (var project in selected.ToList())
        {
            if (context.Data.Query<ProjectTask>().Any(t => t.ProjectCode == project.Code && t.State != TaskState.Done))
                throw new PlatformException(T("{0} still has open tasks.", project.Name));
            project.Status = ProjectStatus.Completed;
            project.EndDate ??= DateOnly.FromDateTime(DateTime.UtcNow);
        }
    }

    [PageAction("Workload", Icon = Icon.Users, Area = ActionArea.Reports)]
    public void Workload(ActionContext<Project> context, IWorkloadService workload)
    {
        var rows = workload.OpenHoursByAssignee(context.Data);
        context.Message(rows.Count == 0 ? T("Nobody has open work.") : string.Join(" · ", rows.Select(r => T("{0}: {1:N1} h", r.Assignee, r.Hours))));
    }

    [PageAction("Dependencies", Icon = Icon.Workflow, Area = ActionArea.Navigation)]
    public void OpenDependencies(ActionContext<Project> context) => context.Open<TaskDependencyDiagram>();
}
