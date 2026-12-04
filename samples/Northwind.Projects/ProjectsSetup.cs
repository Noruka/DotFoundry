using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Events;
using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Projects;

// ---- Eventos ----

/// <summary>Una tarea terminada: lo publica la acción «Done» y lo escucha quien quiera (aquí, las dependencias).</summary>
public sealed record TaskCompleted(int TaskNo, string ProjectCode) : IIntegrationEvent;

public class TaskEvents
{
    /// <summary>Dos tareas no dependen la una de la otra en los dos sentidos.</summary>
    [EventSubscriber(typeof(TaskDependency), TableEvent.OnBeforeInsert)]
    public void CheckDependency(TaskDependency dependency, IDataContext data)
    {
        if (data.Query<TaskDependency>().Any(d => d.FromTaskNo == dependency.ToTaskNo && d.ToTaskNo == dependency.FromTaskNo))
            throw new PlatformException(T("The two tasks already depend on each other the other way round."));
    }

    /// <summary>No se empieza una tarea bloqueada por otra sin terminar (al aceptar el estado en la ficha).</summary>
    [EventSubscriber(typeof(ProjectTask), TableEvent.OnAfterValidate, Field = nameof(ProjectTask.State))]
    public void RespectBlockers(ProjectTask task, IDataContext data)
    {
        if (task.State == TaskState.ToDo) return;
        var from = data.Query<TaskDependency>().Where(d => d.ToTaskNo == task.No && d.Kind != DependencyKind.StartToStart).Select(d => d.FromTaskNo).ToList();
        var blockers = data.Query<ProjectTask>().Count(t => from.Contains(t.No) && t.State != TaskState.Done);
        if (blockers > 0)
            throw new FieldValidationException(nameof(ProjectTask.State), T("{0} task(s) must be finished first.", blockers));
    }

    /// <summary>Imputar horas a una tarea sin empezar la pasa a «In progress»: alguien ya está trabajando en ella.</summary>
    [EventSubscriber(typeof(TimeEntry), TableEvent.OnAfterInsert)]
    public void ReopenOnTime(TimeEntry entry, IDataContext data)
    {
        if (entry.TaskNo is null) return;
        var task = data.Query<ProjectTask>().FirstOrDefault(t => t.No == entry.TaskNo);
        if (task is { State: TaskState.ToDo }) task.MoveTo(TaskState.InProgress);
    }

    /// <summary>Cuando se termina la última tarea abierta, el proyecto activo pasa a revisión de cierre (una nota en su descripción).</summary>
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

// ---- Servicios ----

public sealed record AssigneeLoad(string Assignee, decimal Hours);

public interface IWorkloadService
{
    IReadOnlyList<AssigneeLoad> OpenHoursByAssignee(IDataContext data);
}

/// <summary>Horas pendientes por persona: lo estimado menos lo ya imputado, de las tareas abiertas.</summary>
public sealed class WorkloadService : IWorkloadService
{
    public IReadOnlyList<AssigneeLoad> OpenHoursByAssignee(IDataContext data)
    {
        var open = data.Query<ProjectTask>().Where(t => t.State != TaskState.Done && t.Assignee != null)
            .Select(t => new { t.No, t.Assignee, t.EstimateHours }).ToList();
        var logged = data.Query<TimeEntry>().Where(e => e.TaskNo != null).GroupBy(e => e.TaskNo).Select(g => new { TaskNo = g.Key, Hours = g.Sum(e => e.Hours) })
            .ToDictionary(x => x.TaskNo!.Value, x => x.Hours);
        return open.GroupBy(t => t.Assignee!)
            .Select(g => new AssigneeLoad(g.Key, g.Sum(t => Math.Max(0, t.EstimateHours - logged.GetValueOrDefault(t.No)))))
            .OrderByDescending(l => l.Hours).ToList();
    }
}

public sealed class ProjectsStartup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IWorkloadService, WorkloadService>();
}

// ---- Instalación ----

public sealed class ProjectsLifecycle : ExtensionLifecycle
{
    public override Task OnUpgradePerCompanyAsync(UpgradeContext context) => ProjectsUpgrade.RunAsync(context);

    public override async Task OnInstallPerCompanyAsync(LifecycleContext context)
    {
        if (context.Data.Query<Project>().Any()) return;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        context.Data.Add(new Project { Code = "WEB-2026", Name = "Website relaunch", Status = ProjectStatus.Active, Manager = "Ana", Client = "Northwind Traders Europe", StartDate = today.AddDays(-20), EndDate = today.AddDays(40), BudgetHours = 320, Color = "#2563eb" });
        context.Data.Add(new Project { Code = "APP-MOBILE", Name = "Mobile app", Status = ProjectStatus.Planning, Manager = "Luis", BudgetHours = 600, Color = "#16a34a" });
        await context.Data.SaveChangesAsync(context.CancellationToken);

        var design = new ProjectTask { ProjectCode = "WEB-2026", Title = "Design system", Assignee = "Eva", DueDate = today.AddDays(-2), EstimateHours = 40, Priority = TaskPriority.High };
        design.MoveTo(TaskState.Done);
        var pages = new ProjectTask { ProjectCode = "WEB-2026", Title = "Build pages", Assignee = "Marc", DueDate = today.AddDays(10), EstimateHours = 120, PercentComplete = 30 };
        pages.MoveTo(TaskState.InProgress);
        var content = new ProjectTask { ProjectCode = "WEB-2026", Title = "Migrate content", Assignee = "Eva", DueDate = today.AddDays(18), EstimateHours = 60 };
        var launch = new ProjectTask { ProjectCode = "WEB-2026", Title = "Launch", Assignee = "Ana", DueDate = today.AddDays(40), EstimateHours = 8, Priority = TaskPriority.Critical };
        var order = 0;
        foreach (var task in new[] { design, pages, content, launch })
        {
            task.StartDate = task.PlannedStart();
            task.BoardOrder = order += 10;
            context.Data.Add(task);
        }
        await context.Data.SaveChangesAsync(context.CancellationToken);

        context.Data.Add(new TaskDependency { FromTaskNo = design.No, ToTaskNo = pages.No });
        context.Data.Add(new TaskDependency { FromTaskNo = pages.No, ToTaskNo = launch.No });
        context.Data.Add(new TaskDependency { FromTaskNo = content.No, ToTaskNo = launch.No, Kind = DependencyKind.Blocks });
        context.Data.Add(new TimeEntry { ProjectCode = "WEB-2026", TaskNo = design.No, Date = today.AddDays(-5), Hours = 6, Person = "Eva", Description = "Tokens and components" });
        context.Data.Add(new TimeEntry { ProjectCode = "WEB-2026", TaskNo = pages.No, Date = today.AddDays(-1), Hours = 7.5m, Person = "Marc", Description = "Home and pricing" });
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }
}

// ---- Actualización ----

/// <summary>
/// La versión 1.1 (15/10/2026) añade el inicio de cada tarea (para el Gantt) y su posición en el tablero; la actualización
/// rellena las tareas que ya existían una sola vez por empresa.
/// </summary>
public sealed class ProjectsUpgrade
{
    public const string Tag = "NW-PROJECTS-PLANNING-2026-10";

    public static async Task RunAsync(UpgradeContext context)
    {
        if (await context.HasTagAsync(Tag)) return;
        var order = new Dictionary<TaskState, int>();
        foreach (var task in context.Data.Query<ProjectTask>().OrderBy(t => t.No).ToList())
        {
            task.StartDate ??= task.PlannedStart();
            task.BoardOrder = order[task.State] = order.GetValueOrDefault(task.State) + 10;
        }
        await context.Data.SaveChangesAsync(context.CancellationToken);
        await context.SetTagAsync(Tag);
    }
}

// ---- Permisos ----

[PermissionSet("NW-PROJECTS", "Northwind Projects: project manager")]
public sealed class ProjectManagerPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.AllTables(TablePermission.All).AllPages();
}

[PermissionSet("NW-PROJECTS-TEAM", "Northwind Projects: team member")]
public sealed class TeamMemberPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions
        .Table<Project>(TablePermission.Read)
        .Table<ProjectTask>(TablePermission.Read | TablePermission.Modify)
        .Table<TaskDependency>(TablePermission.Read)
        .Table<TimeEntry>(TablePermission.All)
        .Table<TimeJournalBatch>(TablePermission.Read | TablePermission.Insert)
        .Table<TimeJournalLine>(TablePermission.All)
        .Page<TaskList>().Page<TaskCard>().Page<TimesheetList>().Page<TaskTimePart>().Page<ProjectList>().Page<ProjectCard>()
        .Page<ProjectTasksPart>().Page<ProjectTimePart>().Page<ProjectFiguresFactBox>().Page<TaskDependencyDiagram>()
        .Page<TimeJournal>().Page<TimeJournalBatchList>();
}

// ---- Role Center del jefe de proyecto ----

[Caption("Active projects")]
public class ActiveProjectsCue : CueWidget<Project>
{
    protected override void Build(CueBuilder<Project> cue) => cue
        .Where(p => p.Status, FilterOperator.Equals, ProjectStatus.Active).Icon("folder-kanban").Description("In progress").OpensPage<ProjectList>();
}

[Caption("Overdue tasks")]
public class OverdueTasksCue : CueWidget<ProjectTask>
{
    protected override void Build(CueBuilder<ProjectTask> cue) => cue
        .Where(t => t.State, "<>Done").Where(t => t.DueDate, "<t").Icon("alarm-clock").Description("Past their due date").OpensPage<TaskList>();
}

[Caption("Due this week")]
public class DueThisWeekCue : CueWidget<ProjectTask>
{
    protected override void Build(CueBuilder<ProjectTask> cue) => cue
        .Where(t => t.State, "<>Done").Where(t => t.DueDate, "-CW..CW")
        .Icon("calendar-clock").Description("Open tasks").OpensPage<TaskList>();
}

[Caption("Hours this month")]
public class HoursThisMonthCue : CueWidget<TimeEntry>
{
    protected override void Build(CueBuilder<TimeEntry> cue) => cue
        .Where(e => e.Date, FilterOperator.DateIs, "ThisMonth").Sum(e => e.Hours).Format("N1").Icon("clock").Description("Logged").OpensPage<TimesheetList>();
}

[Caption("Tasks by state")]
public class TasksByStateChart : ChartWidget<ProjectTask>
{
    protected override void Build(ChartBuilder<ProjectTask> chart) => chart.GroupBy(t => t.State).Count().Kind(ChartKind.Donut).Icon("chart-pie").OpensPage<TaskList>();
}

[Caption("Hours by project")]
public class HoursByProjectChart : ChartWidget<TimeEntry>
{
    protected override void Build(ChartBuilder<TimeEntry> chart) => chart
        .Where(e => e.Date, FilterOperator.InLast, 30, "Days").GroupBy(e => e.ProjectCode).Sum(e => e.Hours).Format("N1").Kind(ChartKind.Bar).Icon("chart-column");
}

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

[Profile("NW PROJECTS", Caption = "Project manager"), Caption("Project Manager")]
public class ProjectManagerRoleCenter : RoleCenter
{
    protected override void Build(RoleCenterBuilder roleCenter)
    {
        roleCenter.Widget<ActiveProjectsCue>();
        roleCenter.Widget<OverdueTasksCue>();
        roleCenter.Widget<DueThisWeekCue>();
        roleCenter.Widget<HoursThisMonthCue>();
        roleCenter.Widget<UpcomingTasksList>().Size(6, 8);
        roleCenter.Widget<TasksByStateChart>().Size(3, 8);
        roleCenter.Widget<HoursByProjectChart>().Size(3, 8);
    }
}
