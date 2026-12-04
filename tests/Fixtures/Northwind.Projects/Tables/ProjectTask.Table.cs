using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Projects;

/// <summary>
/// A task. Named <c>ProjectTask</c> to avoid clashing with <see cref="System.Threading.Tasks.Task"/>; its table is
/// <c>task</c>. Single auto-increment key (the diagram's dependencies point to it).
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

    /// <summary>Whether it is done. No column: in a query, filter by state (<c>"&lt;&gt;Done"</c> in a FlowField or a view).</summary>
    public bool Completed => State == TaskState.Done;

    /// <summary>Whether it is still open past its due date (shown in red; in a query, <c>DueDate "..t-1D"</c>).</summary>
    public bool IsOverdue(DateOnly today) => !Completed && DueDate < today;

    /// <summary>Former boolean copies of the state; <c>[Obsoleted(Removed)]</c> drops their columns.</summary>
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

    /// <summary>Position of the card in its board column (10, 20...; the board renumbers it on drop).</summary>
    [Field("board_order"), Caption("Board Order")]
    public int BoardOrder { get; set; }

    /// <summary>Approximate start from the due date and the estimate (eight hours per working day), for version 1.1.</summary>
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

    /// <summary>Changes the state and keeps progress consistent.</summary>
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
