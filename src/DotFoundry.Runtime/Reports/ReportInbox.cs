using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Reports;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Reports;

/// <summary>Estado de un informe pedido en segundo plano.</summary>
public enum ReportInboxStatus
{
    [Style(FieldStyle.StandardAccent)] Queued,
    [Style(FieldStyle.Ambiguous)] Running,
    [Style(FieldStyle.Favorable)] Completed,
    [Style(FieldStyle.Unfavorable)] Failed,
}

/// <summary>
/// Un informe pedido en segundo plano, en la bandeja *Report Inbox* (13/11/2026): quién lo pidió, con qué
/// petición, en qué estado está y, al terminar, el archivo (un campo <c>[Media]</c> del almacenamiento del entorno). Por
/// empresa. Cada usuario ve solo los suyos (<see cref="ReportInboxList"/> filtra por <c>%me</c>); el estado lo escribe el
/// runtime directamente, no quien lo pidió. Las entradas de más de <see cref="ReportRunner.InboxDays"/> días se borran al
/// pedir otro informe y sus archivos los recoge la limpieza diaria del almacenamiento.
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

    /// <summary>El nombre del informe (<see cref="ReportAttribute.Name"/>).</summary>
    [MaxLength(50)]
    [Field("report"), Caption("Report Name")]
    public string Report { get; set; } = string.Empty;

    /// <summary>El caption del informe en el idioma de quien lo pidió.</summary>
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

    /// <summary>El error de un informe fallido.</summary>
    [Field("message"), Caption("Message")]
    public string? Message { get; set; }

    /// <summary>La petición (opciones, filtros y filas) como JSON, para que el trabajo la reproduzca.</summary>
    [Field("request"), Caption("Request")]
    public string Request { get; set; } = "{}";

    /// <summary>El idioma y la región de quien lo pidió (<c>es-ES|es-ES</c>): el trabajo pinta textos, fechas y números como él.</summary>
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
