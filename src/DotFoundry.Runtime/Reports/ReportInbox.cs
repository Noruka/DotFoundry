using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Reports;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Reports;

/// <summary>Status of a report requested in the background.</summary>
public enum ReportInboxStatus
{
    [Style(FieldStyle.StandardAccent)] Queued,
    [Style(FieldStyle.Ambiguous)] Running,
    [Style(FieldStyle.Favorable)] Completed,
    [Style(FieldStyle.Unfavorable)] Failed,
}

/// <summary>
/// A report requested in the background, in the *Report Inbox*: who requested it, with which request, its status and,
/// when finished, the file (a <c>[Media]</c> field in the environment's storage). Per company. Each user sees only their
/// own (<see cref="ReportInboxList"/> filters by <c>%me</c>); the runtime writes the status directly, not the requester.
/// Entries older than <see cref="ReportRunner.InboxDays"/> days are deleted when another report is requested, and the
/// daily storage cleanup collects their files.
/// </summary>
[Table("report_inbox_entry", CopyWithCompany = false), Caption("Report Inbox Entry"), NoChangeLog]
public class ReportInboxEntry : TableEntity
{
    [Key, AutoIncrement]
    [Field("entry_no"), Caption("Entry No.")]
    public int EntryNo { get; set; }

    [UserCode, MaxLength(50)]
    [Field("user_code"), Caption("User")]
    public string? UserCode { get; set; }

    [Field("user_id"), Caption("User ID")]
    public Guid UserId { get; set; }

    /// <summary>The report name (<see cref="ReportAttribute.Name"/>).</summary>
    [MaxLength(50)]
    [Field("report"), Caption("Report Name")]
    public string Report { get; set; } = string.Empty;

    /// <summary>The report caption in the requester's language.</summary>
    [MaxLength(250)]
    [Field("description"), Caption("Report")]
    public string Description { get; set; } = string.Empty;

    [Field("format"), Caption("Format")]
    public ReportFormat Format { get; set; }

    [Field("status"), Caption("Status")]
    public ReportInboxStatus Status { get; set; }

    [Field("requested_at"), Caption("Requested At")]
    public DateTimeOffset RequestedAt { get; set; }

    [Field("completed_at"), Caption("Completed At")]
    public DateTimeOffset? CompletedAt { get; set; }

    [Field("rows"), Caption("Rows")]
    public int Rows { get; set; }

    [Media]
    [Field("file"), Caption("File")]
    public Guid? File { get; set; }

    [MaxLength(250)]
    [Field("file_name"), Caption("File Name")]
    public string? FileName { get; set; }

    /// <summary>The error of a failed report.</summary>
    [Field("message"), Caption("Message")]
    public string? Message { get; set; }

    /// <summary>The request (options, filters and rows) as JSON, so the job can reproduce it.</summary>
    [Field("request"), Caption("Request")]
    public string Request { get; set; } = "{}";

    /// <summary>The requester's language and region (<c>es-ES|es-ES</c>): the job renders texts, dates and numbers as they would see them.</summary>
    [MaxLength(40)]
    [Field("culture"), Caption("Culture")]
    public string? Culture { get; set; }
}

[Page(UsageCategory.ReportsAndAnalysis), Caption("Report Inbox")]
public class ReportInboxList : ListPage<ReportInboxEntry>
{
    protected override void Build(ListBuilder<ReportInboxEntry> list)
    {
        list.SourceTableView(v => v.Where(e => e.UserCode, "%me"));
        list.Column(e => e.Description);
        list.Column(e => e.Format).Width(100);
        list.Column(e => e.Status).Control(FieldControl.Badge).Width(130);
        list.Column(e => e.RequestedAt).Width(170);
        list.Column(e => e.CompletedAt).Width(170);
        list.Column(e => e.Rows).Width(100);
        list.Column(e => e.File).Control(FieldControl.File).Width(180);
        list.Column(e => e.Message);
        list.OrderBy(e => e.EntryNo, descending: true);
        list.View("Completed", v => v.Where(e => e.Status, "Completed"));
        list.View("Failed", v => v.Where(e => e.Status, "Failed"));
        list.RefreshWhile(e => e.Status is ReportInboxStatus.Queued or ReportInboxStatus.Running);
    }
}
