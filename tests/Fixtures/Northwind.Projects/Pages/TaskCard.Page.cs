using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

[Page, Caption("Task Card")]
public class TaskCard : CardPage<ProjectTask>
{
    protected override void Build(CardBuilder<ProjectTask> card)
    {
        card.Group("Task", g =>
        {
            g.Field(t => t.No);
            g.Field(t => t.ProjectCode);
            g.Field(t => t.Title).FullWidth();
            g.Field(t => t.State).Control(FieldControl.ToggleGroup).FullWidth();
            g.Field(t => t.Priority).Control(FieldControl.Radio);
            g.Field(t => t.Assignee);
            g.Field(t => t.StartDate);
            g.Field(t => t.DueDate);
            g.Field(t => t.Labels).Control(FieldControl.Tags);
        });
        card.Group("Effort", g =>
        {
            g.Field(t => t.EstimateHours).Control(FieldControl.Stepper).Range(0, 1000, 0.5);
            g.Field(t => t.PercentComplete).Control(FieldControl.Slider).Range(0, 100, 5);
            g.Field(t => t.HoursLogged).Format("N1");
            g.Field(t => t.BlockedBy).Style<ProjectTask>(t => t.BlockedBy > 0 ? FieldStyle.Unfavorable : FieldStyle.Favorable);
        });
        card.Group("Notes", g =>
        {
            g.Columns(1).Collapsed();
            g.Field(t => t.Notes).Control(FieldControl.RichText);
        });
        card.Part<TaskTimePart>().Caption("Time").Link<TimeEntry>(e => e.TaskNo, t => t.No).Link<TimeEntry>(e => e.ProjectCode, t => t.ProjectCode);
    }
}
