using DotFoundry.Tables;

namespace Northwind.Crm;

/// <summary>Pipeline report options: the request page renders one editor per field, as for an action.</summary>
[Table("pipeline_report_options", Type = TableType.Virtual), Caption("Pipeline Options")]
public class PipelineReportOptions : TableEntity
{
    [Field("include_closed"), Caption("Include Closed")]
    public bool IncludeClosed { get; set; }

    [Field("closing_before"), Caption("Closing Before")]
    public DateOnly? ClosingBefore { get; set; }
}
