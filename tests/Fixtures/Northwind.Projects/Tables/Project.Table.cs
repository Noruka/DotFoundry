using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Projects;

/// <summary>A project. Progress and hours are FlowFields over its tasks and timesheets.</summary>
[Table("project"), Caption("Project")]
public class Project : TableEntity, IComputedFields<Project>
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
    [Field("manager"), Caption("Project Manager"), ToolTip("Who answers for the project's dates and budget.")]
    public string? Manager { get; set; }

    [MaxLength(100)]
    [Field("client"), Caption("Client")]
    public string? Client { get; set; }

    [Field("start_date"), Caption("Start Date")]
    public DateOnly? StartDate { get; set; }

    [Field("end_date"), Caption("End Date")]
    public DateOnly? EndDate { get; set; }

    [Field("budget_hours"), Caption("Budget (h)"), ToolTip("The hours agreed with the client; progress compares the logged hours with them.")]
    public decimal BudgetHours { get; set; }

    [Field("hourly_rate"), Caption("Hourly Rate"), ToolTip("The price of one billable hour, used for the invoiceable amount.")]
    public decimal HourlyRate { get; set; } = 60;

    [MaxLength(9)]
    [Field("color"), Caption("Color")]
    public string? Color { get; set; }

    [Field("description"), Caption("Description")]
    public string? Description { get; set; }

    [Field("task_count"), Caption("Tasks")]
    [Computed]
    public int TaskCount { get; set; }

    [Field("open_tasks"), Caption("Open Tasks")]
    [Computed]
    public int OpenTasks { get; set; }

    [Field("progress"), Caption("Progress %")]
    [Computed]
    public double? Progress { get; set; }

    /// <summary>"Filter totals by" on the project list: hours are summed only within that period (<c>-CM..CM</c>, <c>t-1W..t</c>).</summary>
    [Field("date_filter"), Caption("Date Filter"), FlowFilterField]
    public DateOnly? DateFilter { get; set; }

    [Field("hours_logged"), Caption("Hours Logged")]
    [Computed]
    public decimal HoursLogged { get; set; }

    [Field("billable_hours"), Caption("Billable Hours")]
    [Computed]
    public decimal BillableHours { get; set; }

    [Field("next_due"), Caption("Next Due")]
    [Computed]
    public DateOnly? NextDue { get; set; }

    public override void OnInsert()
    {
        TestField(Code);
        TestField(Name);
    }

    public override void OnValidate(string fieldName)
    {
        if (fieldName is nameof(StartDate) or nameof(EndDate) && StartDate is not null && EndDate < StartDate)
            throw new FieldValidationException(fieldName, T("The project cannot end before it starts."));
        if (fieldName == nameof(BudgetHours) && BudgetHours < 0)
            throw new FieldValidationException(nameof(BudgetHours), T("The budget cannot be negative."));
    }

    public static void Computed(ComputedBuilder<Project> c)
    {
        c.Field(x => x.TaskCount).Count<ProjectTask>((x, p) => p.ProjectCode == x.Code);
        c.Field(x => x.OpenTasks).Count<ProjectTask>((x, p) => p.ProjectCode == x.Code && p.State != TaskState.Done);
        c.Field(x => x.Progress).Average<ProjectTask>(p => p.PercentComplete, (x, p) => p.ProjectCode == x.Code);
        c.Field(x => x.HoursLogged).Sum<TimeEntry>(t => t.Hours, (x, t) => t.ProjectCode == x.Code && x.DateFilter.Matches(t.Date));
        c.Field(x => x.BillableHours).Sum<TimeEntry>(t => t.Hours, (x, t) => t.ProjectCode == x.Code && t.Billable && x.DateFilter.Matches(t.Date));
        c.Field(x => x.NextDue).Min<ProjectTask>(p => p.DueDate, (x, p) => p.ProjectCode == x.Code && p.State != TaskState.Done);
    }
}
