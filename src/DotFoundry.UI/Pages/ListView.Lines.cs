using DotFoundry.Runtime;
using DotFoundry.Runtime.Pages;
using DotFoundry.Tables;
using DotFoundry.UI.Shared;
using Microsoft.EntityFrameworkCore;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.UI.Pages;

/// <summary>New lines in the grid (<c>DelayedInsert</c>) and writing the rows with changes when leaving them.</summary>
public partial class ListView
{
    /// <summary>Rows created inline while editing, at the top of the grid in creation order (latest first).</summary>
    private readonly List<TableEntity> _lines = [];
    /// <summary>Those in <see cref="_lines"/> not yet inserted.</summary>
    private readonly HashSet<Guid> _pending = [];
    /// <summary>Pending lines with some accepted value; an untouched new line is discarded when leaving it.</summary>
    private readonly HashSet<Guid> _touched = [];
    /// <summary>Saved rows with accepted cell changes not yet written (written when leaving them).</summary>
    private readonly HashSet<Guid> _modified = [];

    private bool _saving;
    private bool _savedOnce;
    private bool _saveFailed;

    private SaveState Status => _saving ? SaveState.Saving
        : HasPendingChanges ? (_saveFailed ? SaveState.Error : SaveState.Pending)
        : _savedOnce ? SaveState.Saved
        : SaveState.None;

    /// <summary>
    /// A row is being written, or its write ended. Rendered here because a row is often left outside a list event (when
    /// leaving the page, or on a save the page requests).
    /// </summary>
    private void SetSaving(bool saving)
    {
        _busy = _saving = saving;
        StateHasChanged();
    }

    /// <summary>
    /// "New": with inline insert it adds a line to the grid; otherwise it opens the new card (with the link values).
    /// </summary>
    private async Task NewAsync()
    {
        // In a subpage, the header is saved before creating a line (and inserted if new).
        if (!await HostSavedAsync())
            return;
        if (!InlineInsert)
        {
            Pages.OpenNew(_card!, [.. FixedFilters ?? [], .. Filters ?? []]);
            return;
        }
        if (_grid is null || !await LeaveLinesAsync(except: null))
            return;
        var row = EntityTools.New(Page.Table);
        // SystemId is set now so the grid can tell new lines apart (it is the ItemKey); the interceptor keeps it.
        row.SystemId = Guid.CreateVersion7();
        PartLinks.ApplyDefaults(row, [.. FixedFilters ?? [], .. _gridFilters ?? []]);
        // In a worksheet: the batch, the user and the NewLine values.
        if (Worksheet)
            Worksheets.Prepare(Page, row, _batch);
        // The page's IOnNewRecord, with the row the user was on as the previous one.
        try
        {
            await Triggers.NewRecordAsync(Page, row, _current);
        }
        catch (PlatformException ex)
        {
            Toasts.Error(ex.Message, Page.Caption);
        }
        _pending.Add(row.SystemId);
        _current = row;
        _editing = true;
        if (Worksheet)
        {
            // In a worksheet the new line goes at the end: move to the last page to show it.
            _lines.Add(row);
            if (!Infinite && _total >= 0)
                _state.Pagination.CurrentPage = Math.Max(1, (int)Math.Ceiling((_total + _pending.Count) / (double)PageSize));
        }
        else
            _lines.Insert(0, row);
        StateHasChanged();
        await _grid.RefreshDataAsync();
        // The first cell the user fills in (the key, if typed by the user) opens on its own, with the cursor inside.
        var first = Page.Layout.Columns.Select(c => (Column: c, Field: Page.Field(c.Property))).FirstOrDefault(c => ColumnEditable(c.Field, c.Column));
        if (first.Field is not null)
        {
            await Task.Yield();
            await _grid.StartCellEditAsync(row, first.Field.Key);
        }
    }

    /// <summary>
    /// Leaves the current rows (except <paramref name="except"/>, the row being moved to): closes the open cell, writes
    /// changed rows and inserts new lines; an untouched new line is discarded. If one cannot be written (missing key,
    /// rejected by OnInsert or OnModify, already exists or changed by someone else) a warning is shown, the row keeps
    /// its changes and it returns false so the user does not lose them.
    /// </summary>
    private async Task<bool> LeaveLinesAsync(TableEntity? except)
    {
        if (_pending.Count == 0 && _modified.Count == 0 && _grid?.EditingItem is null) return true;
        if (_grid is not null && _grid.EditingItem is not null && !await _grid.CommitEditAsync())
            return false;
        foreach (var id in _modified.Where(id => id != except?.SystemId).ToList())
        {
            if (_shownRows.GetValueOrDefault(id) is not { } row)
            {
                _modified.Remove(id);
                continue;
            }
            if (!await ModifyRowAsync(row))
                return false;
        }
        foreach (var line in _lines.Where(l => _pending.Contains(l.SystemId) && l.SystemId != except?.SystemId).ToList())
        {
            if (!_touched.Contains(line.SystemId))
            {
                _lines.Remove(line);
                _pending.Remove(line.SystemId);
                continue;
            }
            if (!await InsertLineAsync(line))
                return false;
        }
        // Writes change the count and totals: they are recalculated on the re-read.
        _total = -1;
        if (_grid is not null)
            await _grid.RefreshDataAsync();
        return true;
    }

    private async Task<bool> InsertLineAsync(TableEntity line)
    {
        if (!Page.Table.IsKeyComplete(line))
        {
            _saveFailed = true;
            var missing = Page.Table.KeyToFill.Where(k => k.GetValue(line) is null or "").Select(k => k.Caption);
            Toasts.Error(T("Fill in {0} before leaving the new line.", string.Join(", ", missing)), T("Line not inserted"));
            return false;
        }
        SetSaving(true);
        try
        {
            var id = line.SystemId;
            // In a virtual table SystemId comes from the key: the service sets it on the line when saving.
            await Tables.SaveAsync(Page.Table, line, null);
            // Re-read to get the database values (auto-increment, system stamps with PostgreSQL precision and
            // calculated fields): the row's next edit compares SystemModifiedAt with the database.
            if (!Page.Table.IsVirtual && await Tables.FindAsync(Page.Table, line.SystemId) is { } saved)
                foreach (var field in Page.Table.AllFields)
                    field.SetValue(line, field.GetValue(saved.Entity));
            _pending.Remove(id);
            _touched.Remove(id);
            // In a worksheet the inserted line is already in its database position (at the end): it is no longer
            // in-memory.
            if (Worksheet) _lines.Remove(line);
            if (_total >= 0) _total++;
            _savedOnce = true;
            return true;
        }
        catch (Exception ex) when (ex is PlatformException or DbUpdateException)
        {
            _saveFailed = true;
            var message = UserErrors.SaveMessage(ex);
            Toasts.Error(message, T("Line not inserted"));
            return false;
        }
        finally
        {
            SetSaving(false);
        }
    }

    /// <summary>
    /// Writes a row changed inline as the list read it: the row is read again with its version, must still have the
    /// <c>SystemModifiedAt</c> the list loaded, and is saved with that version, so a change by someone else before or
    /// after this check is rejected with the standard error (<c>DF0382</c>). Then it is re-read to continue with its
    /// database values (system stamps, calculated fields).
    /// </summary>
    private async Task<bool> ModifyRowAsync(TableEntity row)
    {
        SetSaving(true);
        try
        {
            var current = await Tables.FindAsync(Page.Table, row.SystemId);
            if (current is null)
                throw new PlatformException(T("The row no longer exists."));
            if (current.Entity.SystemModifiedAt != row.SystemModifiedAt)
                throw TableService.ChangedSinceRead();
            var draft = row.Clone();
            try
            {
                await Tables.SaveAsync(Page, draft, current.Version);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                throw TableService.ChangedSinceRead(ex);
            }
            if (!Page.Table.IsVirtual && await Tables.FindAsync(Page.Table, row.SystemId) is { } saved)
                foreach (var field in Page.Table.AllFields)
                    field.SetValue(row, field.GetValue(saved.Entity));
            await Records.ApplyAsync(Page, [row]);
            _modified.Remove(row.SystemId);
            _error = null;
            _savedOnce = true;
            return true;
        }
        catch (Exception ex) when (ex is PlatformException or DbUpdateException)
        {
            _saveFailed = true;
            var message = UserErrors.SaveMessage(ex);
            Toasts.Error(message, T("Row not saved"));
            return false;
        }
        finally
        {
            SetSaving(false);
        }
    }
}
