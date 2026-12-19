# Reports

**English** · [Español](es/reports.md)

A report is declared with the SDK (2026-11-13, first PR of the "Reports, Excel and
copy company" plan): a C# class declares which rows it reads (the *dataset*), which options it asks for and how it is
rendered in PDF and in Excel. The platform provides the request page, the preview, the download, background execution
with its inbox, and the permissions. Decisions (2026-10-19 and 2026-11-13): no paid libraries (ClosedXML and
PDFsharp/MigraDoc, MIT), the layout is written in C# with a builder (there is no designer and no RDLC), the PDF preview
goes in an `iframe` (the accepted exception to "Blueprint only"), Inter font and A4 portrait by default.

## Declaring a report

```csharp
[Table("pipeline_report_options", Type = TableType.Virtual), Caption("Pipeline Options")]
public class PipelineReportOptions : TableEntity
{
    [Field("include_closed"), Caption("Include Closed")] public bool IncludeClosed { get; set; }
    [Field("closing_before"), Caption("Closing Before")] public DateOnly? ClosingBefore { get; set; }
}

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
            .RequestFilters(o => o.Stage, o => o.ExpectedClose)
            .Columns(o => o.No, o => o.Title, o => o.Stage, o => o.Amount, o => o.WeightedAmount)
            .Compute("Days to close", (options, o) => o.ExpectedClose is { } d ? d.DayNumber - DateOnly.FromDateTime(DateTime.UtcNow).DayNumber : (int?)null)
            .RequiredByParent();
    }

    protected override void Pdf(PdfLayout<PipelineReportOptions> pdf) => pdf
        .Paper(ReportPaperSize.A4, ReportOrientation.Landscape)
        .Footer(f => f.PageNumbers())
        .Title("Sales Pipeline")
        .ForEach<Account>(account => account
            .Heading(a => $"{a.No} · {a.Name}")
            .Fields(a => a.Type, a => a.Owner)
            .Table<Opportunity>(t => t
                .Column(o => o.No, width: 25)
                .Column(o => o.Title)
                .Column(o => o.Amount, total: true)
                .GroupBy(o => o.Stage)));

    protected override void Excel(ExcelLayout<PipelineReportOptions> excel) => excel
        .Sheet<Opportunity>("Pipeline", s => s
            .WithParent<Account>(a => a.No, a => a.Name)
            .Column(o => o.Title)
            .Column(o => o.Amount)
            .Totals());
}
```

The full sample is in `tests/Fixtures/Northwind.Crm/Reports/` (the pipeline and an account listing with the default
layouts) and `tests/Fixtures/Northwind.Subscriptions/Reports/SubscriptionInvoiceReport.Report.cs` (the invoice, one per page).

- **`[Report("name", category)]`**: the name is the report's identity in the environment and its address
  (`reports/sales-pipeline`); lowercase letters, digits, `-` and `_`, up to 50 characters, unique across extensions
  (`DF0250`, also in the analyzer). With a usage category it appears in Ctrl+K like a page, in its group and with the
  printer icon; the category can also be one of the extension's own (`[Report<FleetCategory>("name")]`, see
  [Extension usage categories](sdk/icons-personalization.md#usage-categories)). `Background = true` always runs it in the background.
- **`ReportDefinition<TOptions>`** or **`ReportDefinition`** (no options). The options are a virtual table without a
  source, like those of an action (`DF0255`): the request page renders an editor per field with `FieldEditor`.
- **Dataset**: a tree of levels. `dataset.Item<T>()` opens a root level and
  `level.Item<TChild>((parent, child) => …)` a child level linked by equalities between columns (`DF0251`). On each level:
  - `Where(r => …)` or `Where((options, r) => …)`: a condition translatable to SQL, with the options as a constant;
  - `RequestFilters(…)`: the fields the user can filter on the request page, with the filter syntax
    (`FilterExpression`), also from the address (`?Account.Type=Customer`);
  - `OrderBy`, `Take(n)` (per parent on a child level), `Caption`;
  - `Columns(…)`: the level's columns; without them, the table's visible fields;
  - `Compute("name", r => …)`, `Compute("name", (options, r) => …)` and `ComputeAsync("name", (scope, r) => …)`:
    columns computed in C#, typed (`DF0253`). `ReportScope<TOptions>` provides the options, `Data` (queries in the
    report's transaction, which is rolled back), the user, the company, `Now` and `Parent<TParent>()`, the parent level's row;
  - `RequiredByParent()`: a parent without rows on this level is left out.
  Fields that cannot be filtered, sorted or shown give `DF0254`.
- **`Pdf(…)`**: `Paper`, `Margins`, `Header`/`Footer` (bands with `Title`, `Text`, `PageNumbers`, `Line`), `Title`, `Text`
  (fixed or with the scope), `Table<T>` (columns with `caption`, `width` in millimeters, `total`, `align`; `GroupBy` with
  subtotals; `WithoutTotals`), `ForEach<T>` (one section per row with `Heading`, `Text`, `Fields`, `Image` from a `[Media]`
  field, tables and sections of its children; `newPagePerRow` for one invoice per page), `Spacer`, `Line`, `PageBreak`.
  When it is not declared (`pdf.Default()`), one table per level with the title, the company, the date and the applied filters.
- **`Excel(…)`**: `Sheet<T>("name", s => s.Column(…).WithParent<TParent>(…).Totals())`. When it is not declared, one sheet
  per level with each parent's key in front. Cells carry their type (number, date, boolean), the header is bold with
  autofilter and the first row frozen; totals are `SUBTOTAL(9, …)`, which respect the autofilter.
- Layout texts (titles, column captions, sheet names) are translated with the catalog of the report's assembly;
  `dotfoundry-translations` extracts them like the rest ([languages](languages.md)).
- A layout that uses a table not in the dataset, a column from another level, a total that is not a number or an image
  that is not `[Media]` gives `DF0252`.

## Opening a report from a page

`[PageReport<SalesPipelineReport>]` on a list or a card puts it in the *Reports* area of its action bar
(`Promoted = true` for its own button, `Caption`, `Icon`, `Area`; it can be repeated). The first level of the dataset must
be the page's table (`DF0256`). From a card it opens the request page with that row (`?record=<SystemId>`); from a list,
with the selected rows (also "all matching"), up to 1,000, which travel through a circuit token
(`ReportLaunches`, `?records=`). Without a selection, it opens the request page without a row filter. On the request page,
"All records" removes that filter.

## The request page

`DotFoundry.UI/Pages/ReportRequestPage` (`reports/{name}`) renders the options, the filters of each level (a badly written
filter is flagged and blocks running), the "Run in the background" switch and the *Preview*, *PDF* and *Excel* buttons. The
preview reads the report, renders it to PDF and shows it in an `iframe` with the signed link from `ActionDownloads`
(`?inline=1` makes `FileEndpoints` serve it with `Content-Disposition: inline`). *PDF* and *Excel* download the file
(`Report_yyyy-mm-dd_hhmm.pdf`).

## Background and inbox

In the background, `ReportRunner.EnqueueAsync` stores the request (options, filters, rows, culture) in a row of the
`report_inbox_entry` system table and enqueues `ReportJobs.RunAsync` in the Hangfire `reports` queue. The job opens the
environment scope, sets the user's culture, **acts as the user who requested it** (`IUserImpersonation`, which in
`DotFoundry.Security` creates their principal with Identity and puts it in `ScopeIdentity`; a deleted or blocked user leaves
the row as failed) and leaves the file in the row (`[Media] File`, in the platform storage) with status `Completed` or
`Failed` and the error message. No automatic retries.

The *Report Inbox* page (Ctrl+K, *Reports and analysis*) lists only the user's rows (`%me`), refreshes itself while
any is queued or running (`RefreshWhile`) and allows downloading and deleting. When enqueuing, the user's rows older
than 30 days are deleted (`ReportRunner.InboxDays`).

## From code

`IReportRunner` (in the SDK) generates a report without a request page:

```csharp
[PageAction("Statement", Area = ActionArea.Reports)]
public async Task Statement(Account account, ActionContext<Account> context, IReportRunner reports)
{
    var output = await reports.RenderAsync<AccountStatementReport>(ReportFormat.Pdf,
        filters: new Dictionary<Type, IReadOnlyDictionary<string, string>> { [typeof(Account)] = new Dictionary<string, string> { ["No"] = account.No } });
    context.Download(output.ToFile());
}
```

## Permissions

Running a report is a permission of its own: a set grants it with `Report<T>()` or with `AllReports()`
(an entry of type *Report* with the full class name, or `*`). `SUPER` runs them all. Ctrl+K, the reports area and the
request page only show those that can be run, and the report reads its data **with the permissions of whoever runs it**
(through `TableService`): a level whose table cannot be read fails with `PermissionDeniedException`. The `LOGIN` set
gives every user the inbox (run the page, read and delete `dotfoundry.report_inbox_entry`). See
[security](security.md).

## Limits

`ReportLimits` (singleton, replaceable): at most 100,000 rows in total (`MaxRows`; exceeding it is an error for the
user, who must filter), reading the root level in batches of 1,000 and the children with one `IN` per batch of 500
parents, so a report with children runs few queries even when it has many rows.

## Internals

| Piece | Where | What it does |
| --- | --- | --- |
| SDK | `DotFoundry.Sdk/Reports` | `ReportAttribute`, `ReportDefinition`, dataset, PDF and Excel builders, `ReportScope`, `IReportRunner`, `PageReportAttribute` |
| Metadata | `DotFoundry.Metadata/MetadataCompiler.Reports.cs`, `ReportMetadata` | Validates (`DF0250`–`DF0256`) and produces `MetadataModel.Reports` |
| Reading | `DotFoundry.Runtime/Reports/ReportReader` | Reads the tree in batches with `TableService.ListAsync` inside a `UnitOfWorkScope` that is rolled back |
| Execution | `DotFoundry.Runtime/Reports/ReportRunner`, `ReportJobs`, `ReportInbox` | Permissions, request, renderers, inbox and job |
| Renderers | `DotFoundry.Reporting` (`PdfReportRenderer`, `ExcelReportRenderer`) | MigraDoc and ClosedXML, registered with `AddDotFoundryReporting()` as `IReportRenderer` |
| UI | `DotFoundry.UI/Pages/ReportRequestPage`, `Shared/PageActions`, `Shell/CommandPalette` | Request page, reports area, Ctrl+K |

`DotFoundry.Reporting` is a separate project so that the runtime does not depend on the PDF and Excel libraries; the host
registers it in `Program.cs`. The Inter font (OFL, license in `Fonts/Inter-LICENSE.txt`) is embedded in the assembly
(`InterFontResolver`), so the PDF comes out the same in a container without installed fonts. **PDFsharp stays on 6.2.4**:
since 6.5 the license is AGPL.

Tests: `ReportCompilerTests` and `ReportRunnerTests` in `tests/DotFoundry.Tests/ReportTests.cs` (batch reading, filters,
limit, permissions, PDF read with PdfPig, Excel with ClosedXML, JSON round trip of the request). Browser walkthrough:
`tests/e2e/reports.mjs`.

## Excel from lists

Exporting a list to Excel does not need a report: every list has *Export to Excel* and *Import from Excel* (2026-11-20, see
[Excel and copy company](sdk/excel-copy-company.md#excel-from-lists)). An export of more than 50,000 rows goes to the same inbox: the
`report_inbox_entry` row has `Report = "@excel"` and in `Request` the page, the columns, the filters, the sort order and the
search; `ReportRunner.RunEntryAsync` generates it with `ExcelListService.RenderStoredAsync`, as the user who requested it.
