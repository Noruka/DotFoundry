using BlazorBlueprint.Components;
using BlazorBlueprint.Primitives;
using BlazorBlueprint.Primitives.DataGrid;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.Pages;
using DotFoundry.Runtime.Personalization;
using DotFoundry.Security;
using DotFoundry.Tables;
using DotFoundry.UI.Services;
using DotFoundry.UI.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.UI.Pages;

/// <summary>Export to and import from Excel.</summary>
public partial class ListView
{
    /// <summary>The query for what the list shows now, without range; saved by every grid read.</summary>
    private ListQuery _view = new();

    /// <summary>
    /// Exports the view: the visible columns in their order and every row matching the filters (or only the selected
    /// ones, if the user prefers). Above the limit, it offers to do it in the background (report inbox).
    /// </summary>
    private async Task ExportToExcelAsync()
    {
        if (_busy || !await LeaveLinesAsync(except: null)) return;
        var query = _view;
        if (SelectedCount > 0 && !_allMatching)
        {
            var only = await Dialogs.ConfirmAsync(T("Export to Excel"), T("Export only the {0} selected rows? Otherwise every row that matches the filters is exported.", SelectedCount),
                new ConfirmDialogOptions { ConfirmText = T("Selected rows"), CancelText = T("All rows") });
            if (only.Confirmed)
                query = query with { Filters = [.. query.Filters, TableService.BySystemId(Page.Table, _state.Selection.SelectedItems.Select(e => e.SystemId).ToList())] };
        }
        var columns = (_columns ?? []).Where(c => !c.Hidden).Select(c => (Layout: c.Item, Field: Page.Field(c.Item.Property)))
            .Where(c => DotFoundry.Runtime.Excel.ExcelListService.Exportable(c.Field))
            .Select(c => new DotFoundry.Runtime.Excel.ExcelColumn(c.Field, Page.TextOrNull(c.Layout.Caption) ?? c.Field.Caption)).ToList();
        _busy = true;
        try
        {
            var file = await Excel.ExportAsync(Page, columns, query);
            Navigation.NavigateTo(Downloads.Issue(new ActionFile(file.FileName, file.ContentType, file.Content), Me.UserId), forceLoad: true);
        }
        catch (DotFoundry.Runtime.Excel.ExcelExportTooLargeException ex)
        {
            _busy = false;
            var background = await Dialogs.ConfirmAsync(T("Export to Excel"), T("{0} Export them in the background? The file will be in the Report Inbox.", ex.Message),
                new ConfirmDialogOptions { ConfirmText = T("Export in the background"), CancelText = T("Cancel") });
            if (!background.Confirmed) return;
            try
            {
                await Excel.EnqueueExportAsync(Page, columns, query);
                Toasts.Success(T("The export is running in the background. The file will be in the Report Inbox."), Page.Caption);
            }
            catch (PlatformException failed)
            {
                _error = failed.Message;
            }
        }
        catch (Exception ex) when (ex is PlatformException or ListQueryException)
        {
            _error = ex.Message;
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>
    /// Imports a workbook: asks for the file, then the mode (add and update, or add only) and whether to only validate.
    /// All or nothing: with errors no row is written and the same workbook is offered back with an "Error" column.
    /// </summary>
    private async Task ImportFromExcelAsync()
    {
        if (_busy) return;
        var chosen = await Dialogs.OpenAsync<ActionFileDialog>(
            new Dictionary<string, object?> { [nameof(ActionFileDialog.Action)] = "excel-import", [nameof(ActionFileDialog.Accept)] = ".xlsx", [nameof(ActionFileDialog.MaxFileSize)] = 10L * 1024 * 1024 },
            new DialogOpenOptions { Title = T("Import from Excel"), Description = T("Choose the .xlsx file. A file exported from this list is a ready-made template."), Size = DialogSize.Default });
        var file = chosen.Cancelled ? null : chosen.GetData<ActionFile>();
        if (file is null || !await LeaveLinesAsync(except: null)) return;
        var table = Models.Current.FindTable(typeof(DotFoundry.Runtime.Excel.ExcelImportOptions));
        if (table is null) return;
        DotFoundry.Runtime.Excel.ExcelImportResult? result = null;
        await Dialogs.OpenAsync<ActionOptionsDialog>(new Dictionary<string, object?>
        {
            [nameof(ActionOptionsDialog.Action)] = "excel-import",
            [nameof(ActionOptionsDialog.Caption)] = T("Import"),
            [nameof(ActionOptionsDialog.Table)] = table,
            [nameof(ActionOptionsDialog.Options)] = new DotFoundry.Runtime.Excel.ExcelImportOptions(),
            [nameof(ActionOptionsDialog.Submit)] = (Func<TableEntity, Task<string?>>)(async options =>
            {
                var chosenOptions = (DotFoundry.Runtime.Excel.ExcelImportOptions)options;
                try
                {
                    result = await Excel.ImportAsync(Page, file.Content, chosenOptions.Mode, chosenOptions.ValidateOnly, Worksheet ? [.. FixedFilters ?? [], .. WorksheetFilters.Where(f => f.Operator == ListOperator.Equals)] : FixedFilters);
                    return null;
                }
                catch (PlatformException ex)
                {
                    return ex.Message;
                }
            }),
        }, new DialogOpenOptions { Title = T("Import from Excel"), Description = file.Name, Size = DialogSize.Default });
        if (result is null) return;
        if (result.Errors.Count > 0)
        {
            var rows = result.Errors.Select(e => e.Row).Distinct().Count();
            var first = string.Join(" ", result.Errors.Take(3).Select(e => T("Row {0}: {1}", e.Row, e.Column is null ? e.Message : $"{e.Column}: {e.Message}")));
            // A long value without spaces (the rejected one) would not wrap in the dialog: give it break points.
            first = TextPatterns.LongWord().Replace(first, m => m.Value + "\u200B");
            var download = await Dialogs.ConfirmAsync(T("Nothing was imported"), $"{(rows == 1 ? T("1 row has errors.") : T("{0} rows have errors.", rows))} {first}",
                new ConfirmDialogOptions { ConfirmText = T("Download the file with errors"), CancelText = T("Close") });
            if (download.Confirmed && result.ErrorFile is { } errors)
                Navigation.NavigateTo(Downloads.Issue(errors, Me.UserId), forceLoad: true);
            return;
        }
        if (!result.Written)
        {
            Toasts.Success(T("The file is correct: {0} rows would be added, {1} updated and {2} left unchanged.", result.Added, result.Modified, result.Unchanged), T("Import from Excel"));
            return;
        }
        Toasts.Success(T("{0} added, {1} updated, {2} unchanged.", result.Added, result.Modified, result.Unchanged), T("Import from Excel"));
        await RefreshAsync();
    }
}
