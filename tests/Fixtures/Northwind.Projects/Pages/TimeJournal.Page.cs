using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Projects;

/// <summary>
/// The time journal: a batch's lines, editable in the grid, with the total hours; "Post" creates one timesheet entry
/// per line and empties the batch. Like every worksheet action it collects errors: a batch with wrong lines reports all of
/// them at once and posts nothing.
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

    [PageAction("Post", Icon = Icon.CheckCheck, Promoted = true, Area = ActionArea.Process, Confirm = "Post the lines of this batch as time entries?",
        Permission = "northwind_projects.time_entry:Insert")]
    public async Task Post(ActionContext<TimeJournalLine> context)
    {
        var lines = context.Batch.OrderBy(l => l.LineNo).ToList();
        if (lines.Count == 0)
            throw new PlatformException(T("There is nothing to post in batch {0}.", context.BatchKey ?? string.Empty));
        foreach (var line in lines)
        {
            var reported = ErrorCollector.Count;
            if (string.IsNullOrEmpty(line.ProjectCode))
                ErrorCollector.Report(UserError.For(line, l => l.ProjectCode, T("Line {0} has no project.", line.LineNo)));
            if (line.Hours <= 0)
                ErrorCollector.Report(UserError.For(line, l => l.Hours, T("Line {0} has no hours.", line.LineNo))
                    .WithAction(ErrorAction.Fix<DeleteJournalLine>(T("Delete line"))));
            if (ErrorCollector.Count > reported) continue;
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
