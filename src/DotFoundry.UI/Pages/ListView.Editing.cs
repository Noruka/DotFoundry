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

/// <summary>Inline editing: which cells can be edited, their errors and writing them.</summary>
public partial class ListView
{
    private bool _editing;
    private bool _editableColumns;
    private IDisposable? _leaving;
    /// <summary>Validation errors per row and field during inline editing.</summary>
    private readonly Dictionary<(Guid Row, string Field), string> _rowErrors = [];

    /// <summary>
    /// Which columns are edited inline: not read-only ones, the key, calculated fields, variables or system fields.
    /// </summary>
    private static bool IsEditable(FieldMetadata field, PageFieldLayout column)
        => !column.ReadOnly && !field.IsKey && !field.IsCalculated && !field.IsVariable && !field.IsSystem;

    /// <summary>The page's and column's Editable rules for a saved row (the server checks them again).</summary>
    private bool RowEditable(TableEntity row, PageFieldLayout column)
        => (Page.Layout.EditableWhen?.Invoke(row) ?? true) && (column.EditableWhen?.Invoke(row) ?? true);

    /// <summary>
    /// The columns that get an editor: the editable ones and, with inline insert, also the key the user types (not an
    /// auto-increment), which only opens on new lines (<see cref="CanEditCell"/>).
    /// </summary>
    private bool ColumnEditable(FieldMetadata field, PageFieldLayout column)
        => IsEditable(field, column) || (InlineInsert && field.IsKey && !field.AutoIncrement && !field.IsSystem && !column.ReadOnly);

    /// <summary>
    /// Whether a cell opens on click: on a new line, any column with an editor; on a saved row, non-key ones with
    /// modify permission.
    /// </summary>
    private bool CanEditCell(TableEntity row, FieldMetadata field, PageFieldLayout column)
        => _editing && ColumnEditable(field, column) && (_pending.Contains(row.SystemId) || (CanModify && IsEditable(field, column) && RowEditable(row, column)));

    /// <summary>
    /// A column rendered as a badge, bar or code (read-only controls) is edited with its type's default control.
    /// </summary>
    private static PageFieldLayout EditLayout(FieldMetadata field, PageFieldLayout column)
        => FieldControls.IsReadOnlyControl(FieldControls.Resolve(field, column)) ? column with { Control = FieldControl.Default, Style = null, StyleSelector = null } : column;

    /// <summary>
    /// Opens the clicked cell; if another one was being edited, the grid accepts its value first (and stays put on
    /// failure). Moving to another row means leaving the current one: it is written first (or inserted, if new), and
    /// if that fails the cell does not open.
    /// </summary>
    private async Task EditCellAsync(TableEntity row, FieldMetadata field)
    {
        // The cell renders the grid's draft while its row is being edited; the grid edits the row itself.
        row = _lines.FirstOrDefault(l => l.SystemId == row.SystemId) ?? _shownRows.GetValueOrDefault(row.SystemId) ?? row;
        _current = row;
        if (_grid is null || !await HostSavedAsync()) return;
        if ((_pending.Any(id => id != row.SystemId) || _modified.Any(id => id != row.SystemId)) && !await LeaveLinesAsync(except: row))
            return;
        SelectOnly(row);
        await _grid.StartCellEditAsync(row, field.Key);
    }

    /// <summary>The row whose cell opens becomes the selected one, as with a click anywhere else in it.</summary>
    private void SelectOnly(TableEntity row)
    {
        if (_selection.Count == 1 && _selection.Contains(row.SystemId) && !_allMatching) return;
        _allMatching = false;
        _state.Selection.ReplaceWith(row);
        SelectionChanged(_state.Selection.SelectedItems);
    }

    /// <summary>
    /// In a subpage, the containing card writes its changes (or is inserted) first; false if it could not.
    /// </summary>
    private async Task<bool> HostSavedAsync() => Host is null || await Host.EnsureSavedAsync();

    /// <summary>Before an action, the header (in a subpage) and the changed or new rows are written.</summary>
    private async Task<bool> SaveBeforeActionAsync()
    {
        var hadPending = HasPendingChanges;
        if (!await HostSavedAsync() || !await LeaveLinesAsync(except: null)) return false;
        if (hadPending) await LeavePromptRenderedAsync();
        return true;
    }

    private bool HasPendingChanges => _modified.Count > 0 || _touched.Count > 0;

    private TaskCompletionSource? _rendered;

    /// <summary>
    /// Waits until the browser has the render without pending changes. NavigationLock arms and disarms the browser's
    /// leave prompt only after a render reaches the browser, so an action that reloads the page right after saving
    /// (Hyperlink) would still get the prompt.
    /// </summary>
    private async Task LeavePromptRenderedAsync()
    {
        var rendered = _rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        StateHasChanged();
        await Task.WhenAny(rendered.Task, Task.Delay(2000));
    }

    private void RowValidated(TableEntity row, FieldMetadata field, string? error)
    {
        if (error is null) _rowErrors.Remove((row.SystemId, field.Key)); else _rowErrors[(row.SystemId, field.Key)] = error;
    }

    private async Task ToggleEditingAsync()
    {
        if (_editing && _grid is not null && !await _grid.CommitEditAsync())
            return; // the row being edited could not be saved: keep editing
        if (_editing && !await LeaveLinesAsync(except: null))
            return; // a new line could not be inserted: keep editing
        _editing = !_editing;
        _rowErrors.Clear();
        if (!_editing && _lines.Count > 0)
        {
            // Inserted lines move to their place according to the list's sort order.
            _lines.Clear();
            if (_grid is not null) await _grid.RefreshDataAsync();
        }
    }

    private async ValueTask OnLeavingAsync(Microsoft.AspNetCore.Components.Routing.LocationChangingContext context)
    {
        if (!await LeaveLinesAsync(except: null))
        {
            Pages.ChildCancelled();
            context.PreventNavigation();
            return;
        }
        // Once pending changes are written, the list may ask to stay (IOnQueryClosePage); not when opening a child.
        if (Embedded || _openError is not null || Pages.OpeningChild || Pages.IsReplacing(context.TargetLocation) || !Page.OnQueryClosePage) return;
        bool close;
        try
        {
            close = await Triggers.QueryCloseAsync(Page, _current);
        }
        catch (PlatformException ex)
        {
            Toasts.Error(ex.Message, Page.Caption);
            close = false;
        }
        if (!close) context.PreventNavigation();
    }

    /// <summary>
    /// When the cell is accepted (Enter, the icon or moving to another cell) the value moves from the draft to the
    /// list's row (with an ItemsProvider the grid does not do it, and extension fields live in nested objects) and the
    /// row becomes pending: it is written when leaving it (<see cref="LeaveLinesAsync"/>). With a validation error the
    /// cell stays open with the message.
    /// </summary>
    private async Task CommitCellAsync(DataGridRowCommitContext<TableEntity> context)
    {
        var draft = context.Item;
        if (_rowErrors.Keys.Any(k => k.Row == draft.SystemId))
        {
            context.Cancel = true;
            return;
        }
        if (_pending.Contains(draft.SystemId))
        {
            // A new line is not saved cell by cell: the value moves from the draft to the row (with an ItemsProvider
            // the
            // grid does not do it) and the row is inserted when leaving the line.
            _touched.Add(draft.SystemId);
            if (context.OriginalItem is { } line)
                foreach (var field in Page.Table.AllFields.Where(f => !f.IsSystem && !f.IsCalculated))
                    field.SetValue(line, field.GetValue(draft));
            return;
        }
        if (context.OriginalItem is { } original && Page.Table.BusinessKey.Any(k => !Equals(k.GetValue(original), k.GetValue(draft))))
        {
            // A saved row's key is not changed inline (it only has an editor for new lines).
            context.Cancel = true;
            return;
        }
        if (context.OriginalItem is { } source)
        {
            var changed = false;
            foreach (var field in Page.Table.AllFields.Where(f => !f.IsSystem && !f.IsCalculated && !f.IsVariable))
            {
                if (Equals(field.GetValue(source), field.GetValue(draft))) continue;
                field.SetValue(source, field.GetValue(draft));
                changed = true;
            }
            if (changed)
            {
                _modified.Add(source.SystemId);
                _shownRows[source.SystemId] = source;
                // The page's variables follow the in-memory row after a field is validated.
                try { await Records.ApplyAsync(Page, [source]); }
                catch (PlatformException ex) { Toasts.Error(ex.Message, T("Page variables not calculated")); }
            }
        }
    }

    /// <summary>A cell's "…" button (AssistEdit): the page method with the row being edited.</summary>
    private async Task<string?> AssistAsync(PageFieldLayout column, TableEntity draft)
    {
        try
        {
            await Triggers.AssistEditAsync(Page, column, draft);
            return null;
        }
        catch (PlatformException ex)
        {
            return ex.Message;
        }
    }

    private void CancelCell(TableEntity row)
    {
        foreach (var key in _rowErrors.Keys.Where(k => k.Row == row.SystemId).ToList())
            _rowErrors.Remove(key);
    }
}
