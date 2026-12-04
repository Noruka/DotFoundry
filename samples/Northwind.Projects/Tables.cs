using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Projects;

public enum ProjectStatus
{
    [Style(FieldStyle.Ambiguous)] Planning,
    [Style(FieldStyle.Favorable)] Active,
    [Caption("On hold"), Style(FieldStyle.Attention)] OnHold,
    [Style(FieldStyle.Subordinate)] Completed,
    [Style(FieldStyle.Unfavorable)] Cancelled,
}

public enum TaskState
{
    [Caption("To do"), Style(FieldStyle.Subordinate)] ToDo,
    [Caption("In progress"), Style(FieldStyle.StandardAccent)] InProgress,
    [Caption("In review"), Style(FieldStyle.Attention)] Review,
    [Style(FieldStyle.Favorable)] Done,
}

public enum TaskPriority
{
    [Style(FieldStyle.Subordinate)] Low,
    Medium,
    [Style(FieldStyle.Attention)] High,
    [Style(FieldStyle.Unfavorable)] Critical,
}

public enum DependencyKind
{
    [Caption("Finish to start"), Style(FieldStyle.StandardAccent)] FinishToStart,
    [Caption("Start to start"), Style(FieldStyle.Ambiguous)] StartToStart,
    [Caption("Blocks"), Style(FieldStyle.Unfavorable)] Blocks,
}

/// <summary>Un proyecto. El avance y las horas son calculados sobre sus tareas y partes de horas.</summary>
[Table("project"), Caption("Project")]
public class Project : TableEntity
{
    [Key, MaxLength(20)]
    [Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [Field("status"), Caption("Status")]
    public ProjectStatus Status { get; set; } = ProjectStatus.Planning;

    [MaxLength(80)]
    [Field("manager"), Caption("Project Manager")]
    public string? Manager { get; set; }

    [MaxLength(100)]
    [Field("client"), Caption("Client")]
    public string? Client { get; set; }

    [Field("start_date"), Caption("Start Date")]
    public DateOnly? StartDate { get; set; }

    [Field("end_date"), Caption("End Date")]
    public DateOnly? EndDate { get; set; }

    [Field("budget_hours"), Caption("Budget (h)")]
    public decimal BudgetHours { get; set; }

    [Field("hourly_rate"), Caption("Hourly Rate")]
    public decimal HourlyRate { get; set; } = 60;

    [MaxLength(9)]
    [Field("color"), Caption("Color")]
    public string? Color { get; set; }

    [Field("description"), Caption("Description")]
    public string? Description { get; set; }

    [Field("task_count"), Caption("Tasks")]
    [FlowField(FlowMethod.Count, typeof(ProjectTask))]
    [FlowFilter(nameof(ProjectTask.ProjectCode), Field = nameof(Code))]
    public int TaskCount { get; set; }

    [Field("open_tasks"), Caption("Open Tasks")]
    [FlowField(FlowMethod.Count, typeof(ProjectTask))]
    [FlowFilter(nameof(ProjectTask.ProjectCode), Field = nameof(Code))]
    [FlowFilter(nameof(ProjectTask.State), Filter = "<>Done")]
    public int OpenTasks { get; set; }

    [Field("progress"), Caption("Progress %")]
    [FlowField(FlowMethod.Average, typeof(ProjectTask), nameof(ProjectTask.PercentComplete))]
    [FlowFilter(nameof(ProjectTask.ProjectCode), Field = nameof(Code))]
    public double? Progress { get; set; }

    /// <summary>«Filter totals by» de la lista de proyectos: las horas se suman solo en ese periodo (<c>-CM..CM</c>, <c>t-1W..t</c>).</summary>
    [Field("date_filter"), Caption("Date Filter"), FlowFilterField]
    public DateOnly? DateFilter { get; set; }

    [Field("hours_logged"), Caption("Hours Logged")]
    [FlowField(FlowMethod.Sum, typeof(TimeEntry), nameof(TimeEntry.Hours))]
    [FlowFilter(nameof(TimeEntry.ProjectCode), Field = nameof(Code))]
    [FlowFilter(nameof(TimeEntry.Date), Field = nameof(DateFilter))]
    public decimal HoursLogged { get; set; }

    [Field("billable_hours"), Caption("Billable Hours")]
    [FlowField(FlowMethod.Sum, typeof(TimeEntry), nameof(TimeEntry.Hours))]
    [FlowFilter(nameof(TimeEntry.ProjectCode), Field = nameof(Code))]
    [FlowFilter(nameof(TimeEntry.Billable), Const = true)]
    [FlowFilter(nameof(TimeEntry.Date), Field = nameof(DateFilter))]
    public decimal BillableHours { get; set; }

    [Field("next_due"), Caption("Next Due")]
    [FlowField(FlowMethod.Min, typeof(ProjectTask), nameof(ProjectTask.DueDate))]
    [FlowFilter(nameof(ProjectTask.ProjectCode), Field = nameof(Code))]
    [FlowFilter(nameof(ProjectTask.State), Filter = "<>Done")]
    public DateOnly? NextDue { get; set; }

    public override void OnInsert()
    {
        TestField(Code, nameof(Code));
        TestField(Name, nameof(Name));
    }

    public override void OnValidate(string fieldName)
    {
        if (fieldName is nameof(StartDate) or nameof(EndDate) && StartDate is not null && EndDate < StartDate)
            throw new FieldValidationException(fieldName, T("The project cannot end before it starts."));
        if (fieldName == nameof(BudgetHours) && BudgetHours < 0)
            throw new FieldValidationException(nameof(BudgetHours), T("The budget cannot be negative."));
    }
}

/// <summary>
/// Una tarea. Se llama <c>ProjectTask</c> para no chocar con <see cref="System.Threading.Tasks.Task"/>; su tabla es
/// <c>task</c>. Clave autoincremental única (las dependencias del diagrama apuntan a ella).
/// </summary>
[Table("task"), Caption("Task")]
public class ProjectTask : TableEntity
{
    [Key, AutoIncrement]
    [Field("no"), Caption("No.")]
    public int No { get; set; }

    [MaxLength(20)]
    [Field("project_code"), Caption("Project")]
    [TableRelation(typeof(Project), DisplayField = nameof(Project.Name), OnDelete = RelationDelete.Cascade)]
    public string ProjectCode { get; set; } = string.Empty;

    [MaxLength(120)]
    [Field("title"), Caption("Title")]
    public string Title { get; set; } = string.Empty;

    [Field("state"), Caption("State")]
    public TaskState State { get; set; } = TaskState.ToDo;

    /// <summary>Si está hecha. Sin columna: en una consulta se filtra por el estado (<c>"&lt;&gt;Done"</c> en un calculado o una vista).</summary>
    public bool Completed => State == TaskState.Done;

    /// <summary>Si sigue abierta y su fecha ya pasó (para pintarla en rojo; en una consulta, <c>DueDate "..t-1D"</c>).</summary>
    public bool IsOverdue(DateOnly today) => !Completed && DueDate < today;

    /// <summary>Las copias booleanas de antes (15/10/2026): sus columnas se borran con <c>[Obsoleted(Removed)]</c>.</summary>
    [Field("completed"), Obsoleted(ObsoleteState.Removed, "Filter State with <>Done.")]
    public bool CompletedColumn { get; set; }

    [Field("overdue"), Obsoleted(ObsoleteState.Removed, "Filter DueDate with ..t-1D and State with <>Done.")]
    public bool OverdueColumn { get; set; }

    [Field("priority"), Caption("Priority")]
    public TaskPriority Priority { get; set; } = TaskPriority.Medium;

    [MaxLength(80)]
    [Field("assignee"), Caption("Assignee")]
    public string? Assignee { get; set; }

    [Field("start_date"), Caption("Start Date")]
    public DateOnly? StartDate { get; set; }

    [Field("due_date"), Caption("Due Date")]
    public DateOnly? DueDate { get; set; }

    /// <summary>Posición de la tarjeta en su columna del tablero (10, 20…; la renumera el tablero al soltarla).</summary>
    [Field("board_order"), Caption("Board Order")]
    public int BoardOrder { get; set; }

    /// <summary>Un inicio aproximado a partir de la fecha y la estimación (ocho horas por día laborable), para la versión 1.1.</summary>
    public DateOnly? PlannedStart() => DueDate?.AddDays(-Math.Max(1, (int)Math.Ceiling(EstimateHours / 8m)) + 1);

    [Field("estimate_hours"), Caption("Estimate (h)")]
    public decimal EstimateHours { get; set; }

    [Field("percent_complete"), Caption("% Complete")]
    public int PercentComplete { get; set; }

    [MaxLength(200)]
    [Field("labels"), Caption("Labels")]
    public string? Labels { get; set; }

    [Field("notes"), Caption("Notes")]
    public string? Notes { get; set; }

    [Field("hours_logged"), Caption("Hours Logged")]
    [FlowField(FlowMethod.Sum, typeof(TimeEntry), nameof(TimeEntry.Hours))]
    [FlowFilter(nameof(TimeEntry.TaskNo), Field = nameof(No))]
    public decimal HoursLogged { get; set; }

    [MaxLength(100)]
    [Field("project_name"), Caption("Project Name")]
    [FlowField(FlowMethod.Lookup, typeof(Project), nameof(Project.Name))]
    [FlowFilter(nameof(Project.Code), Field = nameof(ProjectCode))]
    public string? ProjectName { get; set; }

    [Field("blocked_by"), Caption("Blocked By")]
    [FlowField(FlowMethod.Count, typeof(TaskDependency))]
    [FlowFilter(nameof(TaskDependency.ToTaskNo), Field = nameof(No))]
    [FlowFilter(nameof(TaskDependency.FromState), Filter = "<>Done")]
    public int BlockedBy { get; set; }

    /// <summary>Cambia de estado y deja coherente el avance.</summary>
    public void MoveTo(TaskState state)
    {
        State = state;
        if (Completed) PercentComplete = 100;
        else if (PercentComplete == 100) PercentComplete = 90;
    }

    public override void OnInsert()
    {
        TestField(ProjectCode, nameof(ProjectCode));
        TestField(Title, nameof(Title));
    }

    public override void OnValidate(string fieldName)
    {
        switch (fieldName)
        {
            case nameof(State):
                MoveTo(State);
                break;
            case nameof(PercentComplete) when PercentComplete is < 0 or > 100:
                throw new FieldValidationException(nameof(PercentComplete), T("Use a percentage between 0 and 100."));
            case nameof(PercentComplete) when PercentComplete == 100 && State != TaskState.Done:
                MoveTo(TaskState.Done);
                break;
            case nameof(EstimateHours) when EstimateHours < 0:
                throw new FieldValidationException(nameof(EstimateHours), T("The estimate cannot be negative."));
            case nameof(StartDate) or nameof(DueDate) when StartDate > DueDate:
                throw new FieldValidationException(fieldName, T("The task cannot start after its due date."));
        }
    }
}

/// <summary>Una dependencia entre dos tareas: la tabla de enlaces del diagrama.</summary>
[Table("task_dependency"), Caption("Task Dependency")]
public class TaskDependency : TableEntity
{
    [Key, AutoIncrement]
    [Field("entry_no"), Caption("Entry No.")]
    public int EntryNo { get; set; }

    [Field("from_task_no"), Caption("From Task")]
    [TableRelation(typeof(ProjectTask), DisplayField = nameof(ProjectTask.Title), OnDelete = RelationDelete.Cascade)]
    public int FromTaskNo { get; set; }

    [Field("to_task_no"), Caption("To Task")]
    [TableRelation(typeof(ProjectTask), DisplayField = nameof(ProjectTask.Title), OnDelete = RelationDelete.Cascade)]
    public int ToTaskNo { get; set; }

    [Field("kind"), Caption("Kind")]
    public DependencyKind Kind { get; set; } = DependencyKind.FinishToStart;

    /// <summary>El estado de la tarea origen: «Blocked By» de la tarea destino cuenta las dependencias cuyo origen no está hecho.</summary>
    [Field("from_state"), Caption("From State")]
    [FlowField(FlowMethod.Lookup, typeof(ProjectTask), nameof(ProjectTask.State))]
    [FlowFilter(nameof(ProjectTask.No), Field = nameof(FromTaskNo))]
    public TaskState? FromState { get; set; }

    [Field("from_completed"), Obsoleted(ObsoleteState.Removed, "Replaced by the calculated FromState.")]
    public bool FromCompletedColumn { get; set; }

    public override void OnInsert()
    {
        if (FromTaskNo == ToTaskNo)
            throw new PlatformException(T("A task cannot depend on itself."));
    }
}

/// <summary>Un parte de horas. Se escriben en línea, en la lista o en la ficha de la tarea.</summary>
[Table("time_entry"), Caption("Time Entry")]
public class TimeEntry : TableEntity
{
    [Key, AutoIncrement]
    [Field("entry_no"), Caption("Entry No.")]
    public int EntryNo { get; set; }

    [MaxLength(20)]
    [Field("project_code"), Caption("Project")]
    [TableRelation(typeof(Project), DisplayField = nameof(Project.Name), OnDelete = RelationDelete.Cascade)]
    public string ProjectCode { get; set; } = string.Empty;

    [Field("task_no"), Caption("Task")]
    [TableRelation(typeof(ProjectTask), DisplayField = nameof(ProjectTask.Title), OnDelete = RelationDelete.SetNull)]
    public int? TaskNo { get; set; }

    [Field("date"), Caption("Date")]
    public DateOnly Date { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);

    [Field("hours"), Caption("Hours")]
    public decimal Hours { get; set; }

    [MaxLength(80)]
    [Field("person"), Caption("Person")]
    public string? Person { get; set; }

    [MaxLength(200)]
    [Field("description"), Caption("Description")]
    public string? Description { get; set; }

    [Field("billable"), Caption("Billable")]
    public bool Billable { get; set; } = true;

    [Field("start_time"), Caption("Start")]
    public TimeOnly? StartTime { get; set; }

    public override void OnInsert()
    {
        TestField(ProjectCode, nameof(ProjectCode));
        if (Hours <= 0) throw new FieldValidationException(nameof(Hours), T("Log at least some time."));
    }

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(Hours) && Hours is <= 0 or > 24)
            throw new FieldValidationException(nameof(Hours), T("Hours go from more than 0 to 24 per entry."));
    }
}
