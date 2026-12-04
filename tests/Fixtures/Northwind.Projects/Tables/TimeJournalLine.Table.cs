using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Projects;

/// <summary>A time journal line: becomes a timesheet entry when the batch is posted.</summary>
[Table("time_journal_line"), Caption("Time Journal Line")]
public class TimeJournalLine : TableEntity
{
    [Key, MaxLength(20)]
    [Field("batch_name"), Caption("Batch")]
    [TableRelation(typeof(TimeJournalBatch), OnDelete = RelationDelete.Cascade)]
    public string BatchName { get; set; } = string.Empty;

    [Key, AutoIncrement]
    [Field("line_no"), Caption("Line No.")]
    public int LineNo { get; set; }

    [Field("date"), Caption("Date")]
    public DateOnly Date { get; set; }

    [MaxLength(20)]
    [Field("project_code"), Caption("Project")]
    [TableRelation(typeof(Project), DisplayField = nameof(Project.Name))]
    public string ProjectCode { get; set; } = string.Empty;

    [Field("task_no"), Caption("Task")]
    [TableRelation(typeof(ProjectTask), DisplayField = nameof(ProjectTask.Title), OnDelete = RelationDelete.SetNull)]
    public int? TaskNo { get; set; }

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

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(Hours) && Hours is < 0 or > 24)
            throw new FieldValidationException(nameof(Hours), T("Hours go from more than 0 to 24 per entry."));
    }
}
