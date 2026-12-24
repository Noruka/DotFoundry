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

/// <summary>Opening, picking and deleting rows.</summary>
public partial class ListView
{
    private void ClearSelection()
    {
        _state.Selection.Clear();
        _allMatching = false;
        _selection = [];
        _selectionTotals = null;
    }

    /// <summary>Opens a row's card (from its key or from Detail); the selection does not change.</summary>
    private async Task OpenRow(TableEntity row)
    {
        _current = row;
        // In a subpage, the header is written before opening the line (leaving the page would do it too, but this way a
        // new header moves to its address first and back returns to it).
        if (_drill is not null)
        {
            Pages.OpenList(_drill, [.. _drillLinks.Select(l => l.Row.GetValue(row) is { } value
                ? new ListFilter(l.Target.Key, ListOperator.Equals, value)
                : ListFilter.Of(l.Target.Key, "''"))]);
        }
        else if (_opens is not null && _opensKey is not null && await HostSavedAsync())
        {
            if (_opensKey.GetValue(row) is { } key and not "")
                Pages.OpenKey(_opens, key);
        }
        else if (_card is not null && await HostSavedAsync())
            Pages.OpenRecord(_card, row);
    }

    /// <summary>A lookup's double-click: the clicked row (marked by the first click) is the picked one.</summary>
    private async Task PickAsync()
    {
        if (Picking && !PickMany && _state.Selection.SelectedItems.FirstOrDefault() is { } row)
            await Picked.InvokeAsync(row);
    }

    /// <summary>Detail: opens the selected line's card (only when exactly one is selected).</summary>
    private async Task OpenSelected()
    {
        if (_state.Selection.SelectedItems.FirstOrDefault() is { } row && _state.Selection.SelectedCount == 1)
            await OpenRow(row);
    }

    private async Task DeleteSelectedAsync()
    {
        var count = _allMatching ? _total : SelectedCount;
        var confirmed = await Dialogs.ConfirmAsync(count == 1 ? T("Delete {0} row?", count) : T("Delete {0} rows?", count),
            _allMatching ? T("Every row that matches the current filters will be deleted, not only the ones on screen.") : T("The selected rows will be deleted."),
            new ConfirmDialogOptions { ConfirmText = T("Delete"), CancelText = T("Cancel"), Destructive = true });
        if (!confirmed.Confirmed)
            return;

        _busy = true;
        _error = null;
        try
        {
            var deleted = _allMatching
                ? await Tables.DeleteAsync(Page.Table, _filters)
                : await Tables.DeleteAsync(Page.Table, _state.Selection.SelectedItems.ToList());
            // Selected new lines do not exist in the database yet: they are simply removed.
            foreach (var line in _lines.Where(l => _state.Selection.SelectedItems.Any(s => s.SystemId == l.SystemId)).ToList())
            {
                _lines.Remove(line);
                _pending.Remove(line.SystemId);
                _touched.Remove(line.SystemId);
            }
            foreach (var row in _state.Selection.SelectedItems)
                _modified.Remove(row.SystemId);
            if (_allMatching)
                _modified.Clear();
            ClearSelection();
            _total = -1;
            Toasts.Success(deleted == 1 ? T("{0} row deleted.", deleted) : T("{0} rows deleted.", deleted), Page.Table.Caption);
            if (_grid is not null)
                await _grid.RefreshDataAsync();
        }
        catch (Exception ex) when (ex is PlatformException or Microsoft.EntityFrameworkCore.DbUpdateException)
        {
            _error = UserErrors.SaveMessage(ex);
        }
        finally
        {
            _busy = false;
        }
    }
}
