using Microsoft.EntityFrameworkCore;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Pages;

/// <summary>
/// An open card without UI: the row, its version, pending changes and errors, with autosave. An accepted field is
/// recorded (<see cref="Dirty"/>) and written on leaving, before an action, on reload or when a subpage needs it; a new
/// row is inserted as soon as its key is complete, unless <c>[Page(DelayedInsert = true)]</c>. The Visible and Editable
/// rules look at the saved row, as the server does. Used by the UI card (<c>CardView</c>) and the test kit's
/// <c>TestPage</c>, so both behave the same.
/// </summary>
public sealed class CardSession(PageMetadata page, TableService tables, PageRecordsRunner records, PageTriggerRunner? triggers = null)
{
    private readonly Dictionary<string, string> _errors = [];
    private Task? _saving;
    private IReadOnlySet<string> _prefilled = new HashSet<string>();

    public PageMetadata Page { get; } = page;

    /// <summary>
    /// A new row waits for an explicit save even when its key is complete, whatever the page's <c>DelayedInsert</c>: the
    /// dialog of "New" (<see cref="PageLayout.NewDialog"/>) inserts it with <i>Create</i>.
    /// </summary>
    public bool DeferInsert { get; init; }

    /// <summary>The row being edited (null until loaded).</summary>
    public TableEntity? Entity { get; private set; }

    /// <summary>The version read (<c>xmin</c>); null while the row has not been inserted.</summary>
    public uint? Version { get; private set; }

    /// <summary>The row as saved: the page's Editable and Visible rules look at it.</summary>
    public TableEntity? Stored { get; private set; }

    public bool IsNew => Version is null;
    public bool NotFound { get; set; }

    /// <summary>There are accepted changes not yet written to the database.</summary>
    public bool Dirty { get; private set; }

    /// <summary>It has been written at least once since it was opened.</summary>
    public bool SavedOnce { get; private set; }

    public bool Busy { get; private set; }

    /// <summary>The last save collided with someone else's change: a reload is needed.</summary>
    public bool Conflict { get; private set; }

    /// <summary>The card error (could not save, delete or compute the variables).</summary>
    public string? Error { get; set; }

    /// <summary>Errors per field (field key → message): the values its validation rejected.</summary>
    public IReadOnlyDictionary<string, string> FieldErrors => _errors;

    public bool CanSave => tables.Can(Page.Table, IsNew ? TablePermission.Insert : TablePermission.Modify);

    // A setup table row cannot be deleted (Setup pages have no New or Delete).
    public bool CanDelete => !Page.Table.IsSetup && tables.Can(Page.Table, TablePermission.Delete);

    /// <summary>The key is complete (auto-increment does not count: PostgreSQL assigns it).</summary>
    public bool KeyComplete => Entity is not null && Page.Table.IsKeyComplete(Entity);

    /// <summary>
    /// Whether the row actions wait for the record: a new row only offers them with DelayedInsert and a complete key, and
    /// running one inserts the row first (<see cref="SaveBeforeActionAsync"/>).
    /// </summary>
    public bool ActionsWait => IsNew && !(Page.DelayedInsert && KeyComplete);

    /// <summary>The key fields still to fill in, for notifications.</summary>
    public string MissingKey() => string.Join(", ", Page.Table.KeyToFill.Where(k => k.GetValue(Entity!) is null or "").Select(k => k.Caption));

    /// <summary>The whole card is read-only for this row (the page's Editable).</summary>
    public bool LockedByPage => !IsNew && Stored is not null && Page.Layout.EditableWhen is { } editable && !editable(Stored);

    /// <summary>Whether the field is shown for the row (its Visible).</summary>
    public bool Shown(PageFieldLayout item) => Entity is null || item.VisibleWhen is null || item.VisibleWhen(Entity);

    /// <summary>The groups shown for the row (the group's Visible), with their original position.</summary>
    public IEnumerable<(PageGroupLayout Group, int Index)> VisibleGroups()
        => Page.Layout.Groups.Select((g, i) => (g, i)).Where(g => Entity is null || g.g.VisibleWhen is null || g.g.VisibleWhen(Entity));

    /// <summary>The page's and field's Editable rules on the saved row (a new row is always editable).</summary>
    public bool Editable(PageFieldLayout item)
        => IsNew || Stored is null || ((Page.Layout.EditableWhen?.Invoke(Stored) ?? true) && (item.EditableWhen?.Invoke(Stored) ?? true));

    /// <summary>Whether the card's user can write to the field: what the card renders as an editor, not read-only.</summary>
    public bool CanEdit(PageFieldLayout item)
    {
        var field = Page.Field(item.Property);
        return !(item.ReadOnly || field.IsVariable || field.AutoIncrement || field.IsCalculated || (field.IsKey && !IsNew && !CanRename) || !Editable(item));
    }

    /// <summary>
    /// Whether the key of the saved row can be changed (rename): the table allows it and the card's user can modify it.
    /// The key is edited like any field and the change is written with <see cref="RenameAsync"/>.
    /// </summary>
    public bool CanRename => !IsNew && Page.Table.AllowRename && !Page.Table.IsVirtual && CanSave;

    /// <summary>Whether the key on screen differs from the saved one: a rename is pending confirmation.</summary>
    public bool KeyChanged => !IsNew && Entity is not null && Stored is not null && Page.Table.BusinessKey.Any(k => !Equals(k.GetValue(Entity), k.GetValue(Stored)));

    /// <summary>Undoes the key change on screen (the user did not mean to rename).</summary>
    public void CancelRename()
    {
        if (Entity is null || Stored is null) return;
        foreach (var key in Page.Table.BusinessKey) key.SetValue(Entity, key.GetValue(Stored));
        foreach (var key in Page.Table.BusinessKey) _errors.Remove(key.Key);
        Dirty = Page.Table.AllFields.Any(f => f.IsStored && !f.IsSystem && !Equals(f.GetValue(Entity), f.GetValue(Stored)));
    }

    /// <summary>
    /// Renames the row to the key on screen: first writes the other pending changes with the saved key, then changes the key
    /// (<see cref="TableService.RenameAsync"/>), with the row reread. False, with the error, if it failed: the key reverts
    /// to the saved one.
    /// </summary>
    public async Task<bool> RenameAsync(CancellationToken cancellationToken = default)
    {
        if (Entity is null || Stored is null || IsNew || !KeyChanged) return false;
        var keys = Page.Table.BusinessKey.ToList();
        var newKey = keys.Select(k => k.GetValue(Entity)).ToArray();
        Busy = true;
        Error = null;
        Conflict = false;
        try
        {
            foreach (var key in keys) key.SetValue(Entity, key.GetValue(Stored));
            if (Page.Table.AllFields.Any(f => f.IsStored && !f.IsSystem && !Equals(f.GetValue(Entity), f.GetValue(Stored))))
            {
                var saved = await tables.SaveAsync(Page, Entity, Version, cancellationToken);
                Version = saved.Version;
                Stored = Entity.Clone();
            }
            var renamed = await tables.RenameAsync(Page.Table, Entity.SystemId, Version!.Value, newKey, cancellationToken);
            Entity = renamed.Entity;
            Version = renamed.Version;
            Stored = Entity.Clone();
            Dirty = false;
            SavedOnce = true;
            foreach (var key in keys) _errors.Remove(key.Key);
            await ApplyRecordAsync(cancellationToken);
            return true;
        }
        catch (FieldValidationException ex)
        {
            _errors[Page.Table.FindField(ex.FieldName)?.Key ?? ex.FieldName] = ex.Message;
            Error = ex.Message;
        }
        catch (PlatformException ex)
        {
            Error = ex.Message;
        }
        catch (DbUpdateConcurrencyException)
        {
            Conflict = true;
            Error = T("Someone else changed this row after you opened it. Reload to see the current values; your changes will be lost.");
        }
        catch (DbUpdateException ex)
        {
            Error = ex.InnerException?.Message ?? ex.Message;
        }
        finally
        {
            Busy = false;
        }
        Dirty = Page.Table.AllFields.Any(f => f.IsStored && !f.IsSystem && !Equals(f.GetValue(Entity), f.GetValue(Stored)));
        return false;
    }

    /// <summary>A new row with the C# defaults and the equality filters it was opened with (the subpage link).</summary>
    public void New(IReadOnlyList<ListFilter>? defaults = null)
    {
        Reset();
        Entity = EntityTools.New(Page.Table);
        // Set the SystemId now: it is part of the subpages' mount key, which must not be rebuilt on insert.
        if (!Page.Table.IsVirtual)
            Entity.SystemId = Guid.CreateVersion7();
        PartLinks.ApplyDefaults(Entity, defaults);
        _prefilled = (defaults ?? []).Where(d => d is { Operator: ListOperator.Equals, Value: not null }).Select(d => d.Property).ToHashSet();
        Version = null;
        Stored = null;
        SavedOnce = false;
        NotFound = false;
    }

    /// <summary>
    /// A new row (<see cref="New"/>) filled by the page's <see cref="IOnNewRecord{TEntity}"/>, with the page state. If the
    /// trigger throws, the row keeps what it had and the error goes to <see cref="Error"/>.
    /// </summary>
    public async Task NewAsync(IReadOnlyList<ListFilter>? defaults = null, CancellationToken cancellationToken = default)
    {
        New(defaults);
        if (triggers is null) return;
        try
        {
            await triggers.NewRecordAsync(Page, Entity!, null, cancellationToken);
        }
        catch (PlatformException ex)
        {
            Error = ex.Message;
        }
        Extensibility.ComputedFieldsRunner.ApplyValues(Page.Table, Entity!);
    }

    /// <summary>Reads the row with its version and computes the page variables.</summary>
    public async Task LoadAsync(Guid systemId, CancellationToken cancellationToken = default)
    {
        Reset();
        var record = await tables.FindAsync(Page.Table, systemId, cancellationToken);
        NotFound = record is null;
        Entity = record?.Entity;
        Version = record?.Version;
        Stored = Entity?.Clone();
        if (record?.Warnings is { Count: > 0 } warnings) Error = string.Join(" ", warnings);
        await ApplyRecordAsync(cancellationToken);
    }

    /// <summary>Rereads the already inserted row (after an action or on reload).</summary>
    public Task ReloadAsync(CancellationToken cancellationToken = default)
        => IsNew || Entity is null ? Task.CompletedTask : LoadAsync(Entity.SystemId, cancellationToken);

    private void Reset()
    {
        Error = null;
        Conflict = false;
        Dirty = false;
        _errors.Clear();
    }

    /// <summary>
    /// The result of validating a field (null if accepted). When accepted, the change is pending and a new row with a
    /// complete key is inserted right away (unless DelayedInsert); otherwise the variables are computed with the in-memory record.
    /// </summary>
    public async Task ValidatedAsync(FieldMetadata field, string? error, CancellationToken cancellationToken = default)
    {
        if (error is not null)
        {
            _errors[field.Key] = error;
            return;
        }
        _errors.Remove(field.Key);
        Dirty = true;
        if (!Conflict) Error = null;
        if (_errors.Count == 0 && IsNew && !Page.DelayedInsert && !DeferInsert && KeyComplete && CanSave)
            await AutosaveAsync(cancellationToken);
        else
            // The page variables (IAfterGetRecord) follow the in-memory record after a field is validated.
            await ApplyRecordAsync(cancellationToken);
    }

    /// <summary>One save at a time: if another change arrives while saving, it saves again when done.</summary>
    private async Task AutosaveAsync(CancellationToken cancellationToken)
    {
        if (_saving is { } saving)
        {
            await saving;
            if (!Dirty) return;
        }
        _saving = SaveAsync(cancellationToken);
        try { await _saving; }
        finally { _saving = null; }
    }

    /// <summary>
    /// Finishes the save in progress and writes pending changes; false if something remains unwritten. A new row is only
    /// inserted with a complete key.
    /// </summary>
    public async Task<bool> FlushAsync(CancellationToken cancellationToken = default)
    {
        if (_saving is { } saving)
            await saving;
        if (Dirty && Entity is not null && (!IsNew || KeyComplete) && CanSave)
            await SaveAsync(cancellationToken);
        return !Dirty;
    }

    /// <summary>
    /// A subpage needs the header written (add, edit or open a line): pending changes are written and a new header is
    /// inserted even if untouched. False, with <see cref="Error"/>, if it cannot be.
    /// </summary>
    public async Task<bool> EnsureSavedAsync(CancellationToken cancellationToken = default)
    {
        if (Entity is null) return false;
        if (IsNew && !KeyComplete)
        {
            Error = T("Fill in {0} before adding lines.", MissingKey());
            return false;
        }
        if (IsNew) Dirty = true;
        var saved = await FlushAsync(cancellationToken);
        return saved && !IsNew;
    }

    /// <summary>
    /// The groups and fields the dialog of "New" shows: those of <see cref="PageLayout.NewDialog"/> (or all, if it names
    /// none) that are shown and the user can fill in, plus the key to fill in and the fields that cannot be blank. What the
    /// record was opened with (a subpage's link, what an action passed) is shown too, even if it is read-only.
    /// </summary>
    public IEnumerable<(PageGroupLayout Group, IReadOnlyList<PageFieldLayout> Fields)> NewDialogGroups()
    {
        var chosen = Page.Layout.NewDialog ?? [];
        return VisibleGroups()
            .Select(g => (g.Group, Fields: (IReadOnlyList<PageFieldLayout>)[.. g.Group.Fields.Where(f => Shown(f) && (_prefilled.Contains(Page.Field(f.Property).Key) || (CanEdit(f) && Asked(f))))]))
            .Where(g => g.Fields.Count > 0);

        bool Asked(PageFieldLayout item)
        {
            if (chosen.Count == 0 || chosen.Contains(item.Property)) return true;
            var field = Page.Field(item.Property);
            return Page.Table.KeyToFill.Contains(field) || field.NotBlank;
        }
    }

    /// <summary>
    /// Inserts the new row the dialog of "New" filled in; false, with <see cref="Error"/> or <see cref="FieldErrors"/>, if
    /// it could not be.
    /// </summary>
    public async Task<bool> CreateAsync(CancellationToken cancellationToken = default)
    {
        if (Entity is null || !IsNew) return false;
        if (!KeyComplete)
        {
            Error = T("Fill in {0}.", MissingKey());
            return false;
        }
        return await SaveAsync(cancellationToken);
    }

    /// <summary>
    /// Writes pending changes before an action on the row; if that fails, the action does not run. A new row with
    /// DelayedInsert and a complete key is inserted first.
    /// </summary>
    public Task<bool> SaveBeforeActionAsync(CancellationToken cancellationToken = default)
        => !IsNew ? FlushAsync(cancellationToken)
            : Page.DelayedInsert && KeyComplete ? EnsureSavedAsync(cancellationToken)
            : Task.FromResult(true);

    /// <summary>Writes the record (Insert or Modify). Errors go to <see cref="Error"/> and <see cref="FieldErrors"/>; true if written.</summary>
    public async Task<bool> SaveAsync(CancellationToken cancellationToken = default)
    {
        if (Entity is null) return false;
        // With a changed key, saving means renaming (the card confirms first; the test kit does not).
        if (KeyChanged) return await RenameAsync(cancellationToken);
        Busy = true;
        Error = null;
        Conflict = false;
        try
        {
            Dirty = false;
            var saved = await tables.SaveAsync(Page, Entity, Version, cancellationToken);
            Version = saved.Version;
            SavedOnce = true;
            Stored = Entity.Clone();
            await ApplyRecordAsync(cancellationToken);
            return true;
        }
        catch (FieldValidationException ex)
        {
            _errors[FieldKey(ex.FieldName)] = ex.Message;
            Error = ex.Message;
            Dirty = true;
        }
        catch (CollectedErrorsException ex)
        {
            // Every rule the row breaks is shown next to its field at once.
            foreach (var error in ex.Errors.Where(e => e.Field is not null && (e.Record is null || ReferenceEquals(e.Record, Entity))))
                _errors[FieldKey(error.Field!)] = _errors.TryGetValue(FieldKey(error.Field!), out var other) && other != error.Message ? $"{other} {error.Message}" : error.Message;
            Error = ex.Message;
            Dirty = true;
        }
        catch (PlatformException ex)
        {
            Error = ex.Message;
            Dirty = true;
        }
        catch (DbUpdateConcurrencyException)
        {
            Conflict = true;
            Dirty = true;
            Error = T("Someone else changed this row after you opened it. Reload to see the current values; your changes will be lost.");
        }
        catch (DbUpdateException ex)
        {
            Error = ex.InnerException?.Message ?? ex.Message;
            Dirty = true;
        }
        finally
        {
            Busy = false;
        }
        return false;
    }

    // An error names the property; editors are identified by the field key (in a table extension, "Class.Property").
    private string FieldKey(string name)
        => Page.Table.FindField(name)?.Key ?? Page.Table.AllFields.FirstOrDefault(f => f.Property.Name == name)?.Key ?? name;

    /// <summary>Deletes the row; false, with <see cref="Error"/>, if it failed.</summary>
    public async Task<bool> DeleteAsync(CancellationToken cancellationToken = default)
    {
        if (Entity is null) return false;
        Busy = true;
        try
        {
            // The row as the card read it: if someone changed it since, it is not deleted.
            if (Version is { } version) await tables.DeleteAsync(Page.Table, Entity.SystemId, version, cancellationToken);
            else await tables.DeleteAsync(Page.Table, [Entity.SystemId], cancellationToken);
            Dirty = false;
            return true;
        }
        catch (Exception ex) when (ex is PlatformException or DbUpdateException)
        {
            Error = ex is DbUpdateException { InnerException: { } inner } ? inner.Message : ex.Message;
            return false;
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Computes the page variables for the row (IAfterGetRecord; on the card also after each save).</summary>
    public async Task ApplyRecordAsync(CancellationToken cancellationToken = default)
    {
        if (Entity is null) return;
        // Value computed fields follow edits; those that read data are recomputed on save.
        Extensibility.ComputedFieldsRunner.ApplyValues(Page.Table, Entity);
        // The page state also on the saved row, which is what the Editable rules look at.
        records.StampState(Page, [Entity, Stored]);
        if (!Page.HandlesRecords) return;
        try
        {
            await records.ApplyAsync(Page, [Entity], cancellationToken);
        }
        catch (PlatformException ex)
        {
            Error = ex.Message;
        }
    }
}
