using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Projects;

/// <summary>A timesheet entry. Entered inline, in the list or on the task card.</summary>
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
