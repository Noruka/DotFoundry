using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Projects;

// Diario de horas (versión 1.2, 03/12/2026): las horas se escriben en un lote y «Post» las pasa a partes de horas.

/// <summary>Un lote del diario de horas: cada equipo o semana escribe en el suyo.</summary>
[Table("time_journal_batch"), Caption("Time Journal Batch")]
public class TimeJournalBatch : TableEntity
{
    [Key, MaxLength(20)]
    [Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("description"), Caption("Description")]
    public string? Description { get; set; }
}

/// <summary>Una línea del diario de horas: lo que será un parte de horas al registrar el lote.</summary>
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

[Page(UsageCategory.Lists, DelayedInsert = true), Caption("Time Journal Batches")]
public class TimeJournalBatchList : ListPage<TimeJournalBatch>
{
    protected override void Build(ListBuilder<TimeJournalBatch> list)
    {
        list.Column(b => b.Name).Width(160);
        list.Column(b => b.Description);
    }
}

/// <summary>
/// El diario de horas: las líneas de un lote, editables en el grid, con el total de horas; «Post» crea un parte de horas
/// por línea y vacía el lote.
/// </summary>
[Page(UsageCategory.Tasks), Caption("Time Journal")]
public class TimeJournal : WorksheetPage<TimeJournalLine>
{
    protected override void Build(WorksheetBuilder<TimeJournalLine> sheet)
    {
        sheet.Batch<TimeJournalBatch>(l => l.BatchName, createDefault: "DEFAULT");
        sheet.Column(l => l.Date).Width(140);
        sheet.Column(l => l.ProjectCode).Width(220);
        sheet.Column(l => l.TaskNo).Width(200);
        sheet.Column(l => l.Hours).Format("N2").Width(100).Total();
        sheet.Column(l => l.Person).Width(140);
        sheet.Column(l => l.Description);
        sheet.Column(l => l.Billable).Width(90);
        sheet.OrderBy(l => l.LineNo);
        sheet.NewLine(l => l.Date = DateOnly.FromDateTime(DateTime.Today));
    }

    [PageAction("Post", Icon = "check-check", Promoted = true, Area = ActionArea.Process, Confirm = "Post the lines of this batch as time entries?",
        Permission = "northwind_projects.time_entry:Insert")]
    public async Task Post(ActionContext<TimeJournalLine> context)
    {
        var lines = context.Batch.OrderBy(l => l.LineNo).ToList();
        if (lines.Count == 0)
            throw new PlatformException(T("There is nothing to post in batch {0}.", context.BatchKey ?? string.Empty));
        foreach (var line in lines)
        {
            if (string.IsNullOrEmpty(line.ProjectCode))
                throw new PlatformException(T("Line {0} has no project.", line.LineNo));
            if (line.Hours <= 0)
                throw new PlatformException(T("Line {0} has no hours.", line.LineNo));
            context.Data.Add(new TimeEntry
            {
                ProjectCode = line.ProjectCode, TaskNo = line.TaskNo, Date = line.Date, Hours = line.Hours,
                Person = line.Person, Description = line.Description, Billable = line.Billable,
            });
            context.Data.Remove(line);
        }
        await context.Data.SaveChangesAsync(context.CancellationToken);
        context.Message(T("{0} line(s) posted, {1:N2} hours.", lines.Count, lines.Sum(l => l.Hours)));
    }
}
