using System.Linq.Expressions;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Runtime.Pages;
using DotFoundry.Security;
using DotFoundry.Tables;

namespace DotFoundry.Testing;

/// <summary>
/// A page opened in a test: set values in its fields, read them, run its actions and open its subpages, without a
/// browser. A card uses the same <see cref="CardSession"/> as the UI (validation on leaving the field, deferred save,
/// <c>DelayedInsert</c>, Visible and Editable); a list reads its rows with its filters, its <c>SourceTableView</c> and its
/// per-row variables.
/// </summary>
/// <remarks>
/// Whatever the user could not do fails with a <see cref="DotFoundryTestException"/> (DF0303–DF0309): a field that is
/// missing or not editable, a hidden or unauthorized action. Whatever the extension itself rejects (its rules,
/// an action that throws) arrives as in the UI: <see cref="PlatformException"/> or <see cref="FieldValidationException"/>.
/// </remarks>
public sealed class TestPage<TPage> where TPage : PageDefinition
{
    /// <summary>Rows a list reads: at most the UI's first page (never the whole table).</summary>
    public const int MaxRows = 1000;

    private readonly TestSession _session;
    private readonly CardSession? _card;
    private IReadOnlyList<ListFilter> _fixed = [];
    private IReadOnlyList<ListFilter> _filters = [];
    private IReadOnlyList<TableEntity> _rows = [];
    private readonly HashSet<Guid> _selected = [];
    private bool _allMatching;

    internal TestPage(TestSession session, PageMetadata page)
    {
        _session = session;
        Metadata = page;
        if (page.Kind == PageKind.Card)
            _card = new CardSession(page, session.Tables, session.Services.GetRequiredService<PageRecordsRunner>(), session.Services.GetRequiredService<PageTriggerRunner>());
    }

    /// <summary>The page in the model: its table, layout and actions.</summary>
    public PageMetadata Metadata { get; }

    public bool IsCard => _card is not null;

    // ---- Card ----

    internal async Task LoadCardAsync(Guid systemId, CancellationToken cancellationToken)
    {
        await Card.LoadAsync(systemId, cancellationToken);
        if (Card.NotFound)
            throw new DotFoundryTestException(DotFoundryTestErrors.RecordNotFound, $"{Metadata.Table.Caption} {systemId} does not exist (or the session cannot read it).");
    }

    internal async Task NewCardAsync(IReadOnlyList<ListFilter>? defaults, CancellationToken cancellationToken)
    {
        if (!Card.CanSave)
            throw Denied($"insert into {Metadata.Table.Caption}");
        // Runs the page's IOnNewRecord, as in the UI.
        await Card.NewAsync(defaults, cancellationToken);
    }

    private CardSession Card => _card ?? throw new DotFoundryTestException(DotFoundryTestErrors.PageUnknown, $"'{Metadata.Caption}' is a list: use Rows, Select and InvokeAsync.");

    /// <summary>The card's row as it is now (including validated values not yet written).</summary>
    public TableEntity Record => Card.Entity!;

    /// <summary>The card's row with its type.</summary>
    public TEntity RecordAs<TEntity>() where TEntity : TableEntity => (TEntity)Record;

    /// <summary>The row has not been inserted yet.</summary>
    public bool IsNew => Card.IsNew;

    /// <summary>There are accepted changes not yet written (the card's "Unsaved changes").</summary>
    public bool IsDirty => Card.Dirty;

    /// <summary>The card's error (it could not be saved), like the UI's red notification.</summary>
    public string? Error => Card.Error;

    /// <summary>Errors per field (field key → message).</summary>
    public IReadOnlyDictionary<string, string> FieldErrors => Card.FieldErrors;

    /// <summary>The whole card is read-only for the row (the page's <c>card.Editable(…)</c>).</summary>
    public bool IsReadOnly => Card.LockedByPage;

    /// <summary>
    /// Writes a value to a field as the user would: the field must be visible and editable; it goes through validation
    /// (field properties, the table's and the page's rules and reactions, the validate subscribers) and stays pending, and a new row is
    /// inserted as soon as its key is complete (except with <c>DelayedInsert</c>). If validation rejects it, the
    /// exception propagates and the error stays in <see cref="FieldErrors"/>.
    /// </summary>
    public Task SetAsync<TEntity, TValue>(Expression<Func<TEntity, TValue>> field, TValue value, CancellationToken cancellationToken = default) where TEntity : TableEntity
        => SetAsync(PropertyOf(field).Name, value, cancellationToken);

    /// <inheritdoc cref="SetAsync{TEntity, TValue}"/>
    public async Task SetAsync(string field, object? value, CancellationToken cancellationToken = default)
    {
        var (layout, metadata) = Find(field);
        if (!Card.CanEdit(layout))
            throw new DotFoundryTestException(DotFoundryTestErrors.FieldNotEditable, $"'{metadata.Caption}' cannot be edited on '{Metadata.Caption}' for this row.");
        if (!Card.CanSave)
            throw Denied($"{(IsNew ? "insert into" : "modify")} {Metadata.Table.Caption}");
        string? error = null;
        try
        {
            using var me = FilterExpression.ForUser(_session.User.UserCode);
            await _session.Services.GetRequiredService<EventDispatcher>().ValidateAsync(Record, metadata, value, Metadata, cancellationToken);
        }
        catch (PlatformException ex)
        {
            error = ex.Message;
            await Card.ValidatedAsync(metadata, error, cancellationToken);
            throw;
        }
        await Card.ValidatedAsync(metadata, error, cancellationToken);
        ThrowIfNotSaved();
    }

    /// <summary>The field's value as the page shows it (including FlowFields and page variables).</summary>
    public TValue? Get<TEntity, TValue>(Expression<Func<TEntity, TValue>> field) where TEntity : TableEntity
        => (TValue?)Get(PropertyOf(field).Name);

    public object? Get(string field)
    {
        var (_, metadata) = Find(field);
        return metadata.GetValue(Record);
    }

    /// <summary>How the field looks for the row: whether it is shown and whether it can be edited.</summary>
    public TestField Field<TEntity, TValue>(Expression<Func<TEntity, TValue>> field) where TEntity : TableEntity => Field(PropertyOf(field).Name);

    public TestField Field(string field)
    {
        var (layout, metadata, shown) = Locate(field);
        return new TestField(metadata, shown, shown && Card.CanEdit(layout));
    }

    /// <summary>
    /// The field's "…" button (<c>AssistEdit</c>): runs the page's method with the row and validates the value it
    /// leaves, as in the UI. Throws if the method fails or the field has no AssistEdit.
    /// </summary>
    public async Task AssistEditAsync(string field, CancellationToken cancellationToken = default)
    {
        var (layout, metadata) = Find(field);
        if (layout.AssistEdit is null)
            throw new DotFoundryTestException(DotFoundryTestErrors.FieldNotEditable, $"'{metadata.Caption}' has no AssistEdit on '{Metadata.Caption}'.");
        if (!Card.CanEdit(layout))
            throw new DotFoundryTestException(DotFoundryTestErrors.FieldNotEditable, $"'{metadata.Caption}' cannot be edited on '{Metadata.Caption}' for this row.");
        var before = metadata.GetValue(Record);
        using (FilterExpression.ForUser(_session.User.UserCode))
            await _session.Services.GetRequiredService<PageTriggerRunner>().AssistEditAsync(Metadata, layout, Record, cancellationToken);
        var after = metadata.GetValue(Record);
        metadata.SetValue(Record, before);
        await SetAsync(field, after, cancellationToken);
    }

    /// <inheritdoc cref="AssistEditAsync(string, CancellationToken)"/>
    public Task AssistEditAsync<TEntity, TValue>(Expression<Func<TEntity, TValue>> field, CancellationToken cancellationToken = default) where TEntity : TableEntity
        => AssistEditAsync(PropertyOf(field).Name, cancellationToken);

    /// <summary>
    /// Leaves the page as with "Back": writes pending changes and calls <c>IOnQueryClosePage</c>; false if the page asks
    /// to stay.
    /// </summary>
    public async Task<bool> LeaveAsync(CancellationToken cancellationToken = default)
    {
        if (IsCard) await CloseAsync(cancellationToken);
        var record = IsCard ? (IsNew ? null : Record) : _rows.FirstOrDefault(r => _selected.Contains(r.SystemId));
        using (FilterExpression.ForUser(_session.User.UserCode))
            return await _session.Services.GetRequiredService<PageTriggerRunner>().QueryCloseAsync(Metadata, record, cancellationToken);
    }

    /// <summary>
    /// Writes pending changes, as when leaving the card; if it cannot, throws with the reason and the changes stay
    /// pending.
    /// </summary>
    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        if (IsNew && Card.Dirty && !Card.KeyComplete)
            throw new PlatformException($"Fill in {Card.MissingKey()} to save the new {Metadata.Table.Caption.ToLowerInvariant()}.");
        if (!await Card.FlushAsync(cancellationToken))
            throw new PlatformException(Card.Error ?? $"The {Metadata.Table.Caption.ToLowerInvariant()} could not be saved.");
    }

    /// <summary>Reloads the row (writing pending changes first, like the Reload button).</summary>
    public async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        if (IsCard)
        {
            await CloseAsync(cancellationToken);
            await Card.ReloadAsync(cancellationToken);
        }
        else
            await RefreshAsync(cancellationToken);
    }

    /// <summary>Deletes the card's row (Delete), as after confirming in the UI.</summary>
    public async Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        if (!Card.CanDelete)
            throw Denied($"delete from {Metadata.Table.Caption}");
        if (!await Card.DeleteAsync(cancellationToken))
            throw new PlatformException(Card.Error!);
    }

    /// <summary>
    /// A subpage of the card (<c>Part&lt;T&gt;()</c>), filtered by its link to this row. As in the UI, the header is
    /// written first (a new one is inserted).
    /// </summary>
    public async Task<TestPage<TPart>> PartAsync<TPart>(CancellationToken cancellationToken = default) where TPart : PageDefinition
    {
        var layout = Metadata.Layout.Parts.FirstOrDefault(p => p.PartPageType == typeof(TPart))
            ?? throw new DotFoundryTestException(DotFoundryTestErrors.PageUnknown, $"'{Metadata.Caption}' has no part '{typeof(TPart).Name}'.");
        if (layout.VisibleWhen is { } visible && !visible(Record))
            throw new DotFoundryTestException(DotFoundryTestErrors.PageUnknown, $"The part '{typeof(TPart).Name}' is hidden for this row.");
        if (!await Card.EnsureSavedAsync(cancellationToken))
            throw new PlatformException(Card.Error ?? $"The {Metadata.Table.Caption.ToLowerInvariant()} could not be saved.");
        var part = new TestPage<TPart>(_session, _session.PageOf(typeof(TPart), card: false));
        part.SetFixed(PartLinks.Filters(layout.Links, Record));
        await part.RefreshAsync(cancellationToken);
        return part;
    }

    private void ThrowIfNotSaved()
    {
        if (Card.Error is { } error)
            throw new PlatformException(error);
    }

    // ---- List ----

    internal void SetFilters(IReadOnlyList<ListFilter> filters) => _filters = filters;
    internal void SetFixed(IReadOnlyList<ListFilter> filters) => _fixed = filters;

    /// <summary>
    /// The filters the list is read with: <c>SourceTableView</c>, the subpage link and the test's filters.
    /// </summary>
    public IReadOnlyList<ListFilter> Filters =>
    [
        .. Metadata.Layout.TableView.Select(f => ListFilter.Of(Metadata.Table.Field(f.Property).Key, (string)f.Value!)),
        .. _fixed,
        .. _filters,
    ];

    /// <summary>The list rows (at most <see cref="MaxRows"/>), with their per-row variables computed.</summary>
    public IReadOnlyList<TableEntity> Rows => IsCard ? throw new DotFoundryTestException(DotFoundryTestErrors.PageUnknown, $"'{Metadata.Caption}' is a card: use Record.") : _rows;

    /// <summary>The rows with their type.</summary>
    public IReadOnlyList<TEntity> RowsAs<TEntity>() where TEntity : TableEntity => [.. Rows.Cast<TEntity>()];

    /// <summary>Changes the test's filters (like the filter pane) and reads again.</summary>
    public Task FilterAsync(params string[] filters)
    {
        _filters = [.. filters.Select(f => TestSession.ParseFilter(Metadata.Table, f))];
        return RefreshAsync();
    }

    /// <summary>Reads the rows again; the selection is kept for rows that remain.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        using var me = FilterExpression.ForUser(_session.User.UserCode);
        var sort = Metadata.Layout.OrderBy is { } order ? new[] { new ListSort(Metadata.Table.Field(order).Key, Metadata.Layout.OrderDescending) } : [];
        var page = await _session.Tables.ListAsync(Metadata.Table, new ListQuery { Filters = Filters, Sort = sort, Take = MaxRows }, count: false, cancellationToken);
        await _session.Services.GetRequiredService<PageRecordsRunner>().ApplyAsync(Metadata, page.Items, cancellationToken);
        _rows = page.Items;
        _selected.IntersectWith(_rows.Select(r => r.SystemId));
    }

    /// <summary>
    /// Selects the rows that match the condition (the list's checkboxes), in addition to those already selected.
    /// </summary>
    public TestPage<TPage> Select<TEntity>(Func<TEntity, bool> predicate) where TEntity : TableEntity
    {
        var rows = Rows.OfType<TEntity>().Where(predicate).ToList();
        if (rows.Count == 0)
            throw new DotFoundryTestException(DotFoundryTestErrors.RecordNotFound, $"No row of '{Metadata.Caption}' matches the condition (with its filters).");
        _allMatching = false;
        foreach (var row in rows) _selected.Add(row.SystemId);
        return this;
    }

    /// <summary>"Select all": all rows that match the filters, including those not read.</summary>
    public TestPage<TPage> SelectAll()
    {
        _allMatching = true;
        return this;
    }

    public TestPage<TPage> ClearSelection()
    {
        _allMatching = false;
        _selected.Clear();
        return this;
    }

    // ---- Actions ----

    /// <summary>
    /// Runs an action like its toolbar button: it must be visible and enabled and the session must be allowed to run it.
    /// On a card, pending changes are written first and the row is read again afterwards; on a list, it acts on the
    /// selection and then reads again. If the action asks for options (its dialog), <paramref name="options"/> fills
    /// them; without them it fails with DF0308.
    /// </summary>
    public async Task<TestActionResult> InvokeAsync(string action, Action<TableEntity>? options = null, ActionFile? file = null, CancellationToken cancellationToken = default)
    {
        var metadata = Metadata.FindAction(action)
            ?? throw new DotFoundryTestException(DotFoundryTestErrors.ActionUnavailable, $"'{Metadata.Caption}' has no action '{action}'. Actions: {string.Join(", ", Metadata.Actions.Select(a => a.Name))}.");
        var runner = _session.Services.GetRequiredService<PageActionRunner>();
        if (!await runner.IsAllowedAsync(Metadata, metadata, cancellationToken))
            throw new DotFoundryTestException(DotFoundryTestErrors.ActionDenied, $"User {_session.User.UserCode} cannot run '{metadata.Caption}' on '{Metadata.Caption}'.");
        var target = await TargetAsync(cancellationToken);
        var current = IsCard ? (Card.ActionsWait ? null : IsNew ? Card.Entity : Card.Stored) : _selected.Count == 1 && !_allMatching ? _rows.FirstOrDefault(r => _selected.Contains(r.SystemId)) : null;
        var (visible, enabled) = runner.Availability(metadata, current);
        if (!visible || !enabled || !PageActionRunner.IsEnabled(metadata, target))
            throw new DotFoundryTestException(DotFoundryTestErrors.ActionUnavailable,
                $"'{metadata.Caption}' is {(!visible ? "hidden" : "disabled")} {(IsCard ? "for this row" : $"with {target.Count} selected row(s)")}.");
        TableEntity? values = null;
        if (metadata.Options is { } table)
        {
            if (options is null)
                throw new DotFoundryTestException(DotFoundryTestErrors.ActionOptionsMissing, $"'{metadata.Caption}' asks for {table.Caption}: pass options: o => …");
            values = PageActionRunner.NewOptions(table);
            options(values);
        }
        if (IsCard && !await Card.SaveBeforeActionAsync(cancellationToken))
            throw new PlatformException(Card.Error ?? $"The {Metadata.Table.Caption.ToLowerInvariant()} could not be saved.");
        // A row just inserted by the action may have received another SystemId from its source.
        if (IsCard)
            target = await TargetAsync(cancellationToken);
        var outcome = await runner.RunAsync(Metadata, metadata, target, cancellationToken, file, values);
        if (IsCard)
            await Card.ReloadAsync(cancellationToken);
        else
            await RefreshAsync(cancellationToken);
        return new TestActionResult(_session, outcome);
    }

    /// <summary>
    /// Runs an action that must fail, like <see cref="InvokeAsync"/>, and returns every error it reported: all the collected
    /// ones (<c>CollectErrors</c>, a worksheet's actions) or the one that stopped it, with their record, field and actions.
    /// The page is read again, as after a run. Fails with DF0562 if the action succeeded.
    /// </summary>
    public async Task<IReadOnlyList<UserError>> InvokeFailingAsync(string action, Action<TableEntity>? options = null, ActionFile? file = null, CancellationToken cancellationToken = default)
    {
        try
        {
            await InvokeAsync(action, options, file, cancellationToken);
        }
        catch (PlatformException ex)
        {
            if (IsCard) await Card.ReloadAsync(cancellationToken);
            else await RefreshAsync(cancellationToken);
            return ex.Errors;
        }
        throw new DotFoundryTestException(DotFoundryTestErrors.ActionDidNotFail, $"'{action}' succeeded on '{Metadata.Caption}'; it was expected to fail.");
    }

    /// <summary>
    /// How the toolbar would show the action now (without running it): whether the session can run it, whether it is
    /// shown and whether it is enabled for the current row or selection. Fails with DF0306 if the page has no such action.
    /// </summary>
    public async Task<TestAction> ActionAsync(string action, CancellationToken cancellationToken = default)
    {
        var metadata = Metadata.FindAction(action)
            ?? throw new DotFoundryTestException(DotFoundryTestErrors.ActionUnavailable, $"'{Metadata.Caption}' has no action '{action}'. Actions: {string.Join(", ", Metadata.Actions.Select(a => a.Name))}.");
        var runner = _session.Services.GetRequiredService<PageActionRunner>();
        var allowed = await runner.IsAllowedAsync(Metadata, metadata, cancellationToken);
        var target = await TargetAsync(cancellationToken);
        var current = IsCard ? (Card.ActionsWait ? null : IsNew ? Card.Entity : Card.Stored) : _selected.Count == 1 && !_allMatching ? _rows.FirstOrDefault(r => _selected.Contains(r.SystemId)) : null;
        var (visible, enabled) = runner.Availability(metadata, current);
        return new TestAction(metadata, allowed, visible, enabled && PageActionRunner.IsEnabled(metadata, target));
    }

    private async Task<ActionTarget> TargetAsync(CancellationToken cancellationToken)
    {
        if (IsCard)
            return Card.ActionsWait ? ActionTarget.None : ActionTarget.Record(Metadata.Table, Record.SystemId);
        if (_allMatching)
            return new ActionTarget(Filters, await _session.Tables.CountAsync(Metadata.Table, Filters, cancellationToken));
        return _selected.Count == 0 ? ActionTarget.None : ActionTarget.Rows(Metadata.Table, _selected);
    }

    // ---- Helpers ----

    private (PageFieldLayout Layout, FieldMetadata Field) Find(string name, bool requireShown = true)
    {
        var (layout, field, shown) = Locate(name);
        if (requireShown && !shown)
            throw new DotFoundryTestException(DotFoundryTestErrors.FieldNotOnPage, $"'{field.Caption}' is hidden on '{Metadata.Caption}' for this row.");
        return (layout, field);
    }

    /// <summary>
    /// The page field by key or property, and whether it is shown for the row (its group and its Visible).
    /// </summary>
    private (PageFieldLayout Layout, FieldMetadata Field, bool Shown) Locate(string name)
    {
        var items = IsCard
            ? Metadata.Layout.Groups.SelectMany(g => g.Fields.Select(f => (Item: f, GroupShown: g.VisibleWhen is null || g.VisibleWhen(Record))))
            : Metadata.Layout.Columns.Select(c => (Item: c, GroupShown: true));
        foreach (var (item, groupShown) in items)
        {
            var field = Metadata.Field(item.Property);
            if (field.Key.Equals(name, StringComparison.OrdinalIgnoreCase) || item.Property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return (item, field, groupShown && (!IsCard || Card.Shown(item)));
        }
        throw new DotFoundryTestException(DotFoundryTestErrors.FieldNotOnPage, $"'{Metadata.Caption}' does not show '{name}'.");
    }

    private static PropertyInfo PropertyOf<TEntity, TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var body = selector.Body is UnaryExpression { NodeType: ExpressionType.Convert } unary ? unary.Operand : selector.Body;
        return body is MemberExpression { Member: PropertyInfo property } ? property
            : throw new ArgumentException($"'{selector}' must select a property.", nameof(selector));
    }

    private DotFoundryTestException Denied(string what) => new(DotFoundryTestErrors.ActionDenied, $"User {_session.User.UserCode} has no permission to {what}.");
}

/// <summary>A page action as the toolbar would render it for the current row or selection.</summary>
public sealed record TestAction(PageActionMetadata Metadata, bool IsAllowed, bool IsVisible, bool IsEnabled)
{
    public string Caption => Metadata.Caption;
}

/// <summary>How the user sees a card field for the current row.</summary>
public sealed record TestField(FieldMetadata Metadata, bool IsVisible, bool IsEditable)
{
    public string Caption => Metadata.Caption;
}
