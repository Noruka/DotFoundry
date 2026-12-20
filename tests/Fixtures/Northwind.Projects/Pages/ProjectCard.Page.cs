using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Projects;

[Page(AboutText = "A project with its plan, tasks and time. Hours logged on its tasks count against the budget."), Caption("Project Card")]
public class ProjectCard : CardPage<Project>
{
    protected override void Build(CardBuilder<Project> card)
    {
        card.Layout(CardLayout.Tabs);
        card.Group("General", g =>
        {
            g.Field(p => p.Code);
            g.Field(p => p.Name);
            g.Field(p => p.Status).Control(FieldControl.Select);
            g.Field(p => p.Manager);
            g.Field(p => p.Client);
            g.Field(p => p.Color).Control(FieldControl.Color).Help("Used to tell the project apart in lists and diagrams.");
        });
        card.Group("Planning", g =>
        {
            g.Field(p => p.StartDate);
            g.Field(p => p.EndDate);
            g.Field(p => p.BudgetHours).Control(FieldControl.Stepper).Range(0, 100_000, 8);
            g.Field(p => p.HourlyRate).Control(FieldControl.Currency);
            g.Field(p => p.Progress).Control(FieldControl.Progress);
            g.Field(p => p.HoursLogged).Format("N1");
            g.Field(p => p.BillableHours).Format("N1");
            g.Field(p => p.NextDue);
        });
        card.Group("Description", g =>
        {
            g.Columns(1);
            g.Field(p => p.Description).Control(FieldControl.Markdown);
        });
        card.Part<ProjectTasksPart>().Caption("Tasks").Link<ProjectTask>(t => t.ProjectCode, p => p.Code);
        card.Part<ProjectTimePart>().Caption("Time").Link<TimeEntry>(e => e.ProjectCode, p => p.Code);
        card.FactBox<ProjectFiguresFactBox>();
    }

    /// <summary>The user picks another project in a dialog and its tasks are copied here, not started.</summary>
    [PageAction("Copy tasks from…", Icon = Icon.Copy, Area = ActionArea.Process, Permission = "northwind_projects.task:Insert")]
    public async Task CopyTasks(Project project, ActionContext<Project> context)
    {
        var source = await context.LookupAsync<ProjectList, Project>(new Dictionary<string, string> { [nameof(Project.Code)] = "<>" + project.Code });
        if (source is null) return;
        var tasks = context.Data.Query<ProjectTask>().Where(t => t.ProjectCode == source.Code).OrderBy(t => t.No).ToList();
        foreach (var task in tasks)
            context.Data.Add(new ProjectTask { ProjectCode = project.Code, Title = task.Title, Priority = task.Priority, EstimateHours = task.EstimateHours, Labels = task.Labels });
        context.Message(T("{0} tasks copied from {1}.", tasks.Count, source.Name));
    }

    [PageAction("Invoiceable amount", Icon = Icon.Receipt, Area = ActionArea.Reports)]
    public void Invoiceable(Project project, ActionContext<Project> context)
    {
        var hours = context.Data.Query<TimeEntry>().Where(e => e.ProjectCode == project.Code && e.Billable).Sum(e => (decimal?)e.Hours) ?? 0;
        context.Message(T("{0:N1} billable hours × {1:N2} = {2:N2}.", hours, project.HourlyRate, hours * project.HourlyRate));
    }
}
