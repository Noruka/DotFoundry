# Excel and copy company

**English** · [Español](../es/sdk/excel-copy-company.md)

Two features every extension gets without declaring anything, with options to adjust them: exporting and importing
lists with Excel, and copying a company with all its data.

## Excel from lists

Every list (`ListPage`, `ListPartPage`; not public or embedded ones) has an *Excel* menu (spreadsheet icon) on the right of the bar with
**Export to Excel** and **Import from Excel**, without declaring anything. A page removes them with
`[Page(ExcelExport = false, ExcelImport = false)]`; setting them to `true` on a page that is not a list is `DF0257`.

- **Export** outputs the current view: the filters (from the grid, the panel, the address, the part's link and the
  search), the sort order and the visible columns, with **all** matching rows, not just the loaded ones. With rows
  marked, it asks whether to export only those. Cells carry their type (numbers with the field's decimals, dates,
  booleans; enums by their caption) and the header is the column caption in the language of the person exporting. A
  hidden `_dotfoundry` sheet stores the table, the page and the field of each column, so the file works as a template even if
  captions or the language change. Rows are read in batches of 1,000 with `TableService` (the permissions of the person
  exporting). More than 50,000 rows (`ExcelLimits.MaxExportRows`) are not downloaded immediately: the user confirms and the
  export is queued in the `reports` queue and arrives in their *Report Inbox* (`report = "@excel"`).
- **Import** asks for the `.xlsx` (10 MB at most) and the options: *Add and update* (default; a row whose key already
  exists is modified, only with the whole key in the file) or *Add only*, and *Validate only*. It never deletes. Columns are
  matched through the `_dotfoundry` sheet; without it, by the column caption on the page, the field caption, the key or the
  property name (case-insensitive). Columns that do not match are ignored, as are those that are read-only in the
  list, calculated, system or auto-increment. Each cell is converted to the field's type (`ExcelValues.Convert`: an
  Excel number or date, or text in the importer's language or invariant; enums by caption or
  name, `[Flags]` comma-separated) and validated as on the card (`EventDispatcher.ValidateAsync`: field
  properties, relations, validation rules and subscribers), and the row is saved with `SaveAsync(page, ...)`, with the page's hooks and
  `Editable` rules. A part sets the values of its link on new rows.
- **All or nothing.** The import runs in a transaction with a savepoint per row: if any row fails none is written,
  and the list shows how many failed along with the first one and offers to download the same workbook with an *Error* column
  holding each row's message. *Validate only* does the same and rolls back at the end. If everything goes well: "N added, M updated".
  Insert permissions are required (and modify permissions for *Add and update*); a workbook exported from another table is
  rejected. At most 10,000 rows per file (`ExcelLimits.MaxImportRows`).

From code, `IExcelExport` (in the SDK, `DotFoundry.Files`) exports a table with the columns of its first list (or
those requested, by `Key`) and filters with the filter syntax:

```csharp
[PageAction("Export open tickets", Area = ActionArea.Process)]
public async Task ExportOpen(ActionContext<Ticket> context, IExcelExport excel)
{
    var file = await excel.ExportAsync<Ticket>(new Dictionary<string, string> { ["Status"] = "Open" });
    context.Download(file.FileName, file.ContentType, file.Content);
}
```

Internals: `DotFoundry.Runtime/Excel` (`ExcelListService`, `ExcelValues`, `ExcelLimits`, `IExcelWorkbook`) and the
ClosedXML engine `DotFoundry.Reporting/ExcelListWorkbook`, registered by `AddDotFoundryReporting()`; without an engine, the list does not show the
menu. Tests in `tests/DotFoundry.Tests/ExcelAndCopyCompanyTests.cs`; walkthrough `tests/e2e/excel.mjs`.

## Copy company

The **Copy** action of *Companies* creates a new company with all the data of another one (see
[environments](../environments.md#copy-company)). A per-company table that must not be copied (logs, queues, inboxes)
declares it with `[Table("x", CopyWithCompany = false)]`; on a table that is not per company it is `DF0258`. After copying, in the
same transaction and with the new company as the current one, the integration event `CompanyCopied(Source, Target)` is published
so an extension can adjust whatever it needs:

```csharp
[EventSubscriber]
public void OnCompanyCopied(CompanyCopied copied, IDataContext data)
{
    foreach (var entry in data.Query<SyncState>()) entry.LastSync = null; // the copy starts unsynchronized
}
```
