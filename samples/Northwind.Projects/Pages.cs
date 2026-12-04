using DotFoundry.Events;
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

    [PageAction("Start", Icon = "play", Promoted = true, Permission = "Modify")]
    public void Start(IQueryable<Project> selected)
    {
        foreach (var project in selected.Where(p => p.Status == ProjectStatus.Planning || p.Status == ProjectStatus.OnHold))
        {
            project.Status = ProjectStatus.Active;
            project.StartDate ??= DateOnly.FromDateTime(DateTime.UtcNow);
        }
    }

    [PageAction("Put on hold", Icon = "pause", Group = "Status", Permission = "Modify")]
    public void Hold(IQueryable<Project> selected)
    {
        foreach (var project in selected.Where(p => p.Status == ProjectStatus.Active)) project.Status = ProjectStatus.OnHold;
    }

    [PageAction("Complete", Icon = "flag", Group = "Status", Confirm = "Complete {count} project(s)? Open tasks block it.", Permission = "Modify")]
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

    [PageAction("Workload", Icon = "users", Area = ActionArea.Reports)]
    public void Workload(ActionContext<Project> context, IWorkloadService workload)
    {
        var rows = workload.OpenHoursByAssignee(context.Data);
        context.Message(rows.Count == 0 ? T("Nobody has open work.") : string.Join(" · ", rows.Select(r => T("{0}: {1:N1} h", r.Assignee, r.Hours))));
    }

    [PageAction("Dependencies", Icon = "workflow", Area = ActionArea.Navigation)]
    public void OpenDependencies(ActionContext<Project> context) => context.Open<TaskDependencyDiagram>();
}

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

    [PageAction("Invoiceable amount", Icon = "receipt", Area = ActionArea.Reports)]
    public void Invoiceable(Project project, ActionContext<Project> context)
    {
        var hours = context.Data.Query<TimeEntry>().Where(e => e.ProjectCode == project.Code && e.Billable).Sum(e => (decimal?)e.Hours) ?? 0;
        context.Message(T("{0:N1} billable hours × {1:N2} = {2:N2}.", hours, project.HourlyRate, hours * project.HourlyRate));
    }
}

[Page, Caption("Project Figures")]
public class ProjectFiguresFactBox : FactBoxPage<Project>
{
    protected override void Build(FactBoxBuilder<Project> factBox)
    {
        factBox.Field(p => p.Status);
        factBox.Field(p => p.Progress).Control(FieldControl.Progress);
        factBox.Field(p => p.TaskCount);
        factBox.Field(p => p.OpenTasks);
        factBox.Field(p => p.HoursLogged).Format("N1");
        factBox.Field(p => p.BudgetHours).Format("N0");
        factBox.Field(p => p.NextDue);
    }
}

// ---- Tareas ----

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

    [PageAction("Start", Icon = "play", Promoted = true, Permission = "Modify")]
    public void Start(IQueryable<ProjectTask> selected)
    {
        foreach (var task in selected.Where(t => t.State == TaskState.ToDo)) task.MoveTo(TaskState.InProgress);
    }

    [PageAction("Done", Icon = "check", Promoted = true, Permission = "Modify")]
    public async Task Done(IQueryable<ProjectTask> selected, ActionContext<ProjectTask> context, IEventPublisher events)
    {
        foreach (var task in selected.Where(t => t.State != TaskState.Done).ToList())
        {
            task.MoveTo(TaskState.Done);
            await events.PublishAsync(new TaskCompleted(task.No, task.ProjectCode), context.CancellationToken);
        }
    }
}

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

/// <summary>Las tareas como diagrama: nodos coloreados por estado y flechas por las dependencias, que se crean arrastrando.</summary>
[Page(UsageCategory.ReportsAndAnalysis), Caption("Task Dependencies")]
public class TaskDependencyDiagram : DiagramPage<ProjectTask>
{
    protected override void Build(DiagramBuilder<ProjectTask> diagram)
    {
        diagram.Title(t => t.Title);
        diagram.Subtitle(t => t.ProjectName);
        diagram.Icon("square-check-big");
        diagram.Badge(t => t.State);
        diagram.Accent(t => t.State);
        diagram.Field(t => t.Assignee);
        diagram.Field(t => t.DueDate);
        diagram.NodeSize(DiagramNodeSize.Wide);
        diagram.Links<TaskDependency>(d => d.FromTaskNo, d => d.ToTaskNo)
            .Label<TaskDependency, DependencyKind>(d => d.Kind)
            .Style<TaskDependency, DependencyKind>(d => d.Kind)
            .Line(DiagramLine.Curved)
            .Arrows(DiagramArrows.Forward);
        diagram.CardPage<TaskCard>();
        diagram.OrderBy(t => t.No);
        diagram.Arrangement(DiagramArrangement.Layered);
        diagram.Direction(DiagramDirection.LeftToRight);
        diagram.Editable(create: true, delete: true);
        diagram.MaxNodes(150);
    }
}

/// <summary>
/// Las tareas en un tablero (punto 5): una columna por estado, en el orden del campo BoardOrder. Pasar una tarea a otra
/// columna valida el estado como la ficha (una tarea bloqueada no se cierra); «In review» admite como mucho 5.
/// </summary>
[Page(UsageCategory.Tasks), Caption("Task Board")]
public class TaskBoard : KanbanPage<ProjectTask>
{
    protected override void Build(KanbanBuilder<ProjectTask> board)
    {
        board.Column(t => t.State).Order(t => t.BoardOrder).Limit(TaskState.Review, 5);
        board.Title(t => t.Title).Subtitle(t => t.ProjectName);
        board.Field(t => t.Assignee);
        board.Field(t => t.DueDate);
        board.Badge(t => t.Priority);
        board.Color(t => t.Priority);
        board.CardPage<TaskCard>();
        board.FactBox<ProjectFiguresFactBox>().Link<Project>(p => p.Code, t => t.ProjectCode);
    }
}

/// <summary>
/// Las tareas en un Gantt (punto 5): de su inicio a su fecha, con su avance y las dependencias de <see cref="TaskDependency"/>.
/// Mover o estirar una barra cambia las fechas; arrastrar de una barra a otra crea la dependencia.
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

// ---- Partes de horas ----

[Page(UsageCategory.Tasks, DelayedInsert = true), Caption("Timesheet")]
public class TimesheetList : ListPage<TimeEntry>
{
    protected override void Build(ListBuilder<TimeEntry> list)
    {
        list.Column(e => e.EntryNo).Width(90);
        list.Column(e => e.Date).Width(140);
        list.Column(e => e.ProjectCode).Width(180);
        list.Column(e => e.TaskNo).Width(200);
        list.Column(e => e.StartTime).Width(110);
        list.Column(e => e.Hours).Format("N2").Width(100);
        list.Column(e => e.Person);
        list.Column(e => e.Description);
        list.Column(e => e.Billable).Width(90);
        list.OrderBy(e => e.Date, descending: true);
    }
}

[Page(DelayedInsert = true), Caption("Time")]
public class ProjectTimePart : ListPartPage<TimeEntry>
{
    protected override void Build(ListBuilder<TimeEntry> list)
    {
        list.Column(e => e.Date).Width(140);
        list.Column(e => e.TaskNo).Width(200);
        list.Column(e => e.Hours).Format("N2").Width(100);
        list.Column(e => e.Person);
        list.Column(e => e.Description);
        list.Column(e => e.Billable).Width(90);
        list.OrderBy(e => e.Date, descending: true);
        list.Paging(PagingMode.Pages, 10);
    }
}

[Page(DelayedInsert = true), Caption("Time")]
public class TaskTimePart : ListPartPage<TimeEntry>
{
    protected override void Build(ListBuilder<TimeEntry> list)
    {
        list.Column(e => e.Date).Width(140);
        list.Column(e => e.Hours).Format("N2").Width(100);
        list.Column(e => e.Person);
        list.Column(e => e.Description);
        list.OrderBy(e => e.Date, descending: true);
        list.Paging(PagingMode.Pages, 10);
    }
}
