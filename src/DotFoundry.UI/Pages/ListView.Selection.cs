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

/// <summary>The selected rows and what an action runs on.</summary>
public partial class ListView
{
    private HashSet<Guid> _selection = [];
    private HashSet<Guid> _previousSelection = [];

    private void SelectionChanged(IReadOnlyCollection<TableEntity> selected)
    {
        _previousSelection = _selection;
        _selection = selected.Select(e => e.SystemId).ToHashSet();
        if (selected.Count == 0)
            _allMatching = false;
        // The newly marked row becomes the current row; if unmarked, the last one still marked.
        _current = selected.FirstOrDefault(e => !_previousSelection.Contains(e.SystemId)) ?? selected.LastOrDefault() ?? _current;
        if (Picking && PickMany)
            _ = InvokeAsync(() => MarkedRows.InvokeAsync([.. selected]));
        else if (Picking)
            _ = InvokeAsync(() => Marked.InvokeAsync(selected.FirstOrDefault()));
        Inspection.Changed();
        if (_totals.Count > 0)
            _ = InvokeAsync(async () => { await RefreshSelectionTotalsAsync(); StateHasChanged(); });
    }

    private void SelectAllMatching()
    {
        _allMatching = true;
        _selectionTotals = null;
    }

    /// <summary>
    /// Rows read, by id: the grid selection keeps the instance from when it was marked and misses re-reads.
    /// </summary>
    private readonly Dictionary<Guid, TableEntity> _shownRows = [];

    /// <summary>The row the actions' Enabled/Visible are evaluated on: the single selected one, as last read.</summary>
    private TableEntity? ActionRecord()
    {
        if (_allMatching || _state.Selection.SelectedCount != 1)
            return null;
        var selected = _state.Selection.SelectedItems.First();
        return _shownRows.GetValueOrDefault(selected.SystemId) ?? selected;
    }

    /// <summary>What a page action runs on: the whole selection (by filters if "all matching") or nothing.</summary>
    private ActionTarget CurrentTarget() => (_allMatching
        ? new ActionTarget(_filters, _total)
        : ActionTarget.Rows(Page.Table, _state.Selection.SelectedItems.Select(e => e.SystemId).ToList())) with
        {
            // In a worksheet, all lines of the batch (and of the user) go in ActionContext.Batch.
            Batch = Worksheet ? [.. FixedFilters ?? [], .. WorksheetFilters] : [],
            BatchKey = _batch,
        };

    /// <summary>After an action the list reloads: the selection is kept by id and the total is counted again.</summary>
    private async Task OnActionExecuted(ActionOutcome outcome)
    {
        _error = null;
        await RefreshAsync();
    }
}
