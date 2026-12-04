using DotFoundry.Pages;
using DotFoundry.Reports;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Crm;

// ---- Reports: the pipeline by stage, with options, grouping and totals ----

/// <summary>Pipeline report options: the request page renders one editor per field, as for an action.</summary>
[Table("pipeline_report_options", Type = TableType.Virtual), Caption("Pipeline Options")]
public class PipelineReportOptions : TableEntity
{
    [Field("include_closed"), Caption("Include Closed")]
    public bool IncludeClosed { get; set; }

    [Field("closing_before"), Caption("Closing Before")]
    public DateOnly? ClosingBefore { get; set; }
}

/// <summary>
/// Sales pipeline by account: one section per account with its opportunities grouped by stage, amounts and weighted
/// amounts with totals. Listed in Ctrl+K (Reports and Analysis) and in the accounts' report area.
/// </summary>
[Report("sales-pipeline", UsageCategory.ReportsAndAnalysis), Caption("Sales Pipeline")]
public class SalesPipelineReport : ReportDefinition<PipelineReportOptions>
{
    protected override void Dataset(DatasetBuilder<PipelineReportOptions> dataset)
    {
        var accounts = dataset.Item<Account>()
            .RequestFilters(a => a.No, a => a.Type, a => a.Owner)
            .OrderBy(a => a.Name);
        accounts.Item<Opportunity>((a, o) => o.AccountNo == a.No)
            .Where((options, o) => options.IncludeClosed || !o.Closed)
            .Where((options, o) => options.ClosingBefore == null || o.ExpectedClose < options.ClosingBefore)
            .RequestFilters(o => o.Stage, o => o.ExpectedClose)
            .OrderBy(o => o.Stage)
            .Columns(o => o.No, o => o.Title, o => o.Stage, o => o.ExpectedClose, o => o.Amount, o => o.Probability, o => o.WeightedAmount)
            .Compute("Days to close", (options, o) => o.ExpectedClose is { } close ? close.DayNumber - DateOnly.FromDateTime(DateTime.UtcNow).DayNumber : (int?)null)
            .RequiredByParent();
    }

    protected override void Pdf(PdfLayout<PipelineReportOptions> pdf) => pdf
        .Paper(ReportPaperSize.A4, ReportOrientation.Landscape)
        .Header(h => h.Text(s => $"{s.CompanyName} · {s.Now.ToLocalTime():d}"))
        .Footer(f => f.PageNumbers())
        .Title("Sales Pipeline")
        .Text(s => s.Options.IncludeClosed ? T("Open and closed opportunities") : T("Open opportunities"), PdfTextStyle.Small)
        .ForEach<Account>(account => account
            .Heading(a => $"{a.No} · {a.Name}")
            .Fields(a => a.Type, a => a.Industry, a => a.Owner, a => a.City)
            .Table<Opportunity>(t => t
                .Column(o => o.No, width: 25)
                .Column(o => o.Title)
                .Column(o => o.ExpectedClose, width: 28)
                .Column("Days to close", width: 24)
                .Column(o => o.Amount, width: 30, total: true)
                .Column(o => o.Probability, width: 22)
                .Column(o => o.WeightedAmount, width: 32, total: true)
                .GroupBy(o => o.Stage))
            .Spacer());

    protected override void Excel(ExcelLayout<PipelineReportOptions> excel) => excel
        .Sheet<Opportunity>("Pipeline", s => s
            .WithParent<Account>(a => a.No, a => a.Name, a => a.Owner)
            .Column(o => o.No)
            .Column(o => o.Title)
            .Column(o => o.Stage)
            .Column(o => o.ExpectedClose)
            .Column("Days to close")
            .Column(o => o.Amount)
            .Column(o => o.Probability)
            .Column(o => o.WeightedAmount)
            .Totals());
}

/// <summary>Account list with the default layout: a table in the PDF and a sheet in Excel, with nothing else declared.</summary>
[Report("account-list", UsageCategory.ReportsAndAnalysis), Caption("Account List")]
public class AccountListReport : ReportDefinition
{
    protected override void Dataset(DatasetBuilder<NoReportOptions> dataset) => dataset.Item<Account>()
        .RequestFilters(a => a.Type, a => a.Industry, a => a.Country)
        .Columns(a => a.No, a => a.Name, a => a.Type, a => a.Industry, a => a.City, a => a.Country, a => a.Employees)
        .OrderBy(a => a.Name);
}
