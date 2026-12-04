using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Projects;

/// <summary>A project. Progress and hours are FlowFields over its tasks and timesheets.</summary>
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

    /// <summary>"Filter totals by" on the project list: hours are summed only within that period (<c>-CM..CM</c>, <c>t-1W..t</c>).</summary>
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
