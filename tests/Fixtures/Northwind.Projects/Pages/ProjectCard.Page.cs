using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Projects;

[Page, Caption("Project Card")]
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

    [PageAction("Invoiceable amount", Icon = Icon.Receipt, Area = ActionArea.Reports)]
    public void Invoiceable(Project project, ActionContext<Project> context)
    {
        var hours = context.Data.Query<TimeEntry>().Where(e => e.ProjectCode == project.Code && e.Billable).Sum(e => (decimal?)e.Hours) ?? 0;
        context.Message(T("{0:N1} billable hours × {1:N2} = {2:N2}.", hours, project.HourlyRate, hours * project.HourlyRate));
    }
}
