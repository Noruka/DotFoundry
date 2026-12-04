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
/// Una página abierta en una prueba: se ponen valores en sus campos, se leen, se ejecutan
/// sus acciones y se abren sus subpáginas, sin navegador. Una ficha usa la misma <see cref="CardSession"/> que la
/// interfaz (validación al salir del campo, guardado diferido, <c>DelayedInsert</c>, Visible y Editable); una lista lee
/// sus filas con sus filtros, su <c>SourceTableView</c> y sus variables por fila.
/// </summary>
/// <remarks>
/// Lo que el usuario no podría hacer falla con un <see cref="DotFoundryTestException"/> (DF0303–DF0309): un campo que no está
/// o no se edita, una acción oculta o sin permiso. Lo que rechazaría la propia extensión (su <c>OnValidate</c>, una acción
/// que lanza) llega como en la interfaz: <see cref="PlatformException"/> o <see cref="FieldValidationException"/>.
/// </remarks>
public sealed class TestPage<TPage> where TPage : PageDefinition
{
    /// <summary>Filas que lee una lista: las de la primera página de la interfaz, como mucho (nunca la tabla entera).</summary>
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

    /// <summary>La página en el modelo: su tabla, su disposición y sus acciones.</summary>
    public PageMetadata Metadata { get; }

    public bool IsCard => _card is not null;

    // ---- Ficha ----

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
        // Con IOnNewRecord de la página (03/12/2026), como en la interfaz.
        await Card.NewAsync(defaults, cancellationToken);
    }

    private CardSession Card => _card ?? throw new DotFoundryTestException(DotFoundryTestErrors.PageUnknown, $"'{Metadata.Caption}' is a list: use Rows, Select and InvokeAsync.");

    /// <summary>La fila de la ficha tal como está ahora (con lo validado aún sin escribir).</summary>
    public TableEntity Record => Card.Entity!;

    /// <summary>La fila de la ficha con su tipo.</summary>
    public TEntity RecordAs<TEntity>() where TEntity : TableEntity => (TEntity)Record;

    /// <summary>La fila aún no se ha insertado.</summary>
    public bool IsNew => Card.IsNew;

    /// <summary>Hay cambios aceptados sin escribir (el «Unsaved changes» de la ficha).</summary>
    public bool IsDirty => Card.Dirty;

    /// <summary>El error de la ficha (no se pudo guardar), como el aviso rojo de la interfaz.</summary>
    public string? Error => Card.Error;

    /// <summary>Errores por campo (clave del campo → mensaje).</summary>
    public IReadOnlyDictionary<string, string> FieldErrors => Card.FieldErrors;

    /// <summary>La ficha entera es de solo lectura para la fila (<c>card.Editable(…)</c> de la página).</summary>
    public bool IsReadOnly => Card.LockedByPage;

    /// <summary>
    /// Escribe un valor en un campo como el usuario: el campo tiene que estar visible y ser editable; pasa por su
    /// validación (<c>OnValidate</c>, propiedades del campo, suscriptores <c>OnAfterValidate</c>) y queda pendiente, y una fila
    /// nueva se inserta en cuanto su clave está completa (salvo con <c>DelayedInsert</c>). Si la validación lo rechaza, la
    /// excepción sigue y el error queda en <see cref="FieldErrors"/>.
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
            await _session.Services.GetRequiredService<EventDispatcher>().ValidateAsync(Record, metadata, value, cancellationToken);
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

    /// <summary>El valor del campo tal como lo muestra la página (también calculados y variables de la página).</summary>
    public TValue? Get<TEntity, TValue>(Expression<Func<TEntity, TValue>> field) where TEntity : TableEntity
        => (TValue?)Get(PropertyOf(field).Name);

    public object? Get(string field)
    {
        var (_, metadata) = Find(field);
        return metadata.GetValue(Record);
    }

    /// <summary>Cómo se ve el campo para la fila: si se muestra y si se puede editar.</summary>
    public TestField Field<TEntity, TValue>(Expression<Func<TEntity, TValue>> field) where TEntity : TableEntity => Field(PropertyOf(field).Name);

    public TestField Field(string field)
    {
        var (layout, metadata, shown) = Locate(field);
        return new TestField(metadata, shown, shown && Card.CanEdit(layout));
    }

    /// <summary>
    /// El botón «…» del campo (<c>AssistEdit</c>, 03/12/2026): ejecuta el método de la página con la fila y valida el valor que
    /// deje, como en la interfaz. Lanza si el método falla o el campo no tiene AssistEdit.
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
    /// Sale de la página como con «Back» (03/12/2026): escribe lo pendiente y llama a <c>IOnQueryClosePage</c>; false si la
    /// página pide quedarse.
    /// </summary>
    public async Task<bool> LeaveAsync(CancellationToken cancellationToken = default)
    {
        if (IsCard) await CloseAsync(cancellationToken);
        var record = IsCard ? (IsNew ? null : Record) : _rows.FirstOrDefault(r => _selected.Contains(r.SystemId));
        using (FilterExpression.ForUser(_session.User.UserCode))
            return await _session.Services.GetRequiredService<PageTriggerRunner>().QueryCloseAsync(Metadata, record, cancellationToken);
    }

    /// <summary>Escribe lo pendiente, como al salir de la ficha; si no se puede, lanza con el motivo y lo pendiente sigue.</summary>
    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        if (IsNew && Card.Dirty && !Card.KeyComplete)
            throw new PlatformException($"Fill in {Card.MissingKey()} to save the new {Metadata.Table.Caption.ToLowerInvariant()}.");
        if (!await Card.FlushAsync(cancellationToken))
            throw new PlatformException(Card.Error ?? $"The {Metadata.Table.Caption.ToLowerInvariant()} could not be saved.");
    }

    /// <summary>Recarga la fila (escribiendo antes lo pendiente, como el botón Recargar).</summary>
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

    /// <summary>Borra la fila de la ficha (Delete), como tras confirmar en la interfaz.</summary>
    public async Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        if (!Card.CanDelete)
            throw Denied($"delete from {Metadata.Table.Caption}");
        if (!await Card.DeleteAsync(cancellationToken))
            throw new PlatformException(Card.Error!);
    }

    /// <summary>
    /// Una subpágina de la ficha (<c>Part&lt;T&gt;()</c>), filtrada por su enlace con esta fila. Como en la interfaz, la
    /// cabecera se escribe antes (una nueva se inserta).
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

    // ---- Lista ----

    internal void SetFilters(IReadOnlyList<ListFilter> filters) => _filters = filters;
    internal void SetFixed(IReadOnlyList<ListFilter> filters) => _fixed = filters;

    /// <summary>Los filtros con los que se lee la lista: <c>SourceTableView</c>, el enlace de la subpágina y los de la prueba.</summary>
    public IReadOnlyList<ListFilter> Filters =>
    [
        .. Metadata.Layout.TableView.Select(f => ListFilter.Of(Metadata.Table.Field(f.Property).Key, (string)f.Value!)),
        .. _fixed,
        .. _filters,
    ];

    /// <summary>Las filas de la lista (como mucho <see cref="MaxRows"/>), con sus variables por fila calculadas.</summary>
    public IReadOnlyList<TableEntity> Rows => IsCard ? throw new DotFoundryTestException(DotFoundryTestErrors.PageUnknown, $"'{Metadata.Caption}' is a card: use Record.") : _rows;

    /// <summary>Las filas con su tipo.</summary>
    public IReadOnlyList<TEntity> RowsAs<TEntity>() where TEntity : TableEntity => [.. Rows.Cast<TEntity>()];

    /// <summary>Cambia los filtros de la prueba (como el panel de filtros) y vuelve a leer.</summary>
    public Task FilterAsync(params string[] filters)
    {
        _filters = [.. filters.Select(f => TestSession.ParseFilter(Metadata.Table, f))];
        return RefreshAsync();
    }

    /// <summary>Vuelve a leer las filas; la selección se conserva para las filas que siguen.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        using var me = FilterExpression.ForUser(_session.User.UserCode);
        var sort = Metadata.Layout.OrderBy is { } order ? new[] { new ListSort(Metadata.Table.Field(order).Key, Metadata.Layout.OrderDescending) } : [];
        var page = await _session.Tables.ListAsync(Metadata.Table, new ListQuery { Filters = Filters, Sort = sort, Take = MaxRows }, count: false, cancellationToken);
        await _session.Services.GetRequiredService<PageRecordsRunner>().ApplyAsync(Metadata, page.Items, cancellationToken);
        _rows = page.Items;
        _selected.IntersectWith(_rows.Select(r => r.SystemId));
    }

    /// <summary>Marca las filas que cumplen la condición (las casillas de la lista), además de las ya marcadas.</summary>
    public TestPage<TPage> Select<TEntity>(Func<TEntity, bool> predicate) where TEntity : TableEntity
    {
        var rows = Rows.OfType<TEntity>().Where(predicate).ToList();
        if (rows.Count == 0)
            throw new DotFoundryTestException(DotFoundryTestErrors.RecordNotFound, $"No row of '{Metadata.Caption}' matches the condition (with its filters).");
        _allMatching = false;
        foreach (var row in rows) _selected.Add(row.SystemId);
        return this;
    }

    /// <summary>«Seleccionar todo»: todas las filas que cumplen los filtros, también las que no se leyeron.</summary>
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

    // ---- Acciones ----

    /// <summary>
    /// Ejecuta una acción como el botón de la barra: tiene que estar visible y habilitada y la sesión tiene que poder
    /// ejecutarla. En una ficha, antes se escribe lo pendiente y después se vuelve a leer la fila; en una lista, actúa sobre
    /// la selección y después se relee. Si la acción pide opciones (su diálogo), <paramref name="options"/> las rellena;
    /// sin ellas falla con DF0308.
    /// </summary>
    public async Task<TestActionResult> InvokeAsync(string action, Action<TableEntity>? options = null, ActionFile? file = null, CancellationToken cancellationToken = default)
    {
        var metadata = Metadata.FindAction(action)
            ?? throw new DotFoundryTestException(DotFoundryTestErrors.ActionUnavailable, $"'{Metadata.Caption}' has no action '{action}'. Actions: {string.Join(", ", Metadata.Actions.Select(a => a.Name))}.");
        var runner = _session.Services.GetRequiredService<PageActionRunner>();
        if (!await runner.IsAllowedAsync(Metadata, metadata, cancellationToken))
            throw new DotFoundryTestException(DotFoundryTestErrors.ActionDenied, $"User {_session.User.UserCode} cannot run '{metadata.Caption}' on '{Metadata.Caption}'.");
        var target = await TargetAsync(cancellationToken);
        var current = IsCard ? (IsNew ? null : Card.Stored) : _selected.Count == 1 && !_allMatching ? _rows.FirstOrDefault(r => _selected.Contains(r.SystemId)) : null;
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
        var outcome = await runner.RunAsync(Metadata, metadata, target, cancellationToken, file, values);
        if (IsCard)
            await Card.ReloadAsync(cancellationToken);
        else
            await RefreshAsync(cancellationToken);
        return new TestActionResult(_session, outcome);
    }

    /// <summary>
    /// Cómo vería la barra la acción ahora (sin ejecutarla): si la sesión puede ejecutarla, si se muestra y si está
    /// habilitada para la fila o la selección actual. Falla con DF0306 si la página no tiene esa acción.
    /// </summary>
    public async Task<TestAction> ActionAsync(string action, CancellationToken cancellationToken = default)
    {
        var metadata = Metadata.FindAction(action)
            ?? throw new DotFoundryTestException(DotFoundryTestErrors.ActionUnavailable, $"'{Metadata.Caption}' has no action '{action}'. Actions: {string.Join(", ", Metadata.Actions.Select(a => a.Name))}.");
        var runner = _session.Services.GetRequiredService<PageActionRunner>();
        var allowed = await runner.IsAllowedAsync(Metadata, metadata, cancellationToken);
        var target = await TargetAsync(cancellationToken);
        var current = IsCard ? (IsNew ? null : Card.Stored) : _selected.Count == 1 && !_allMatching ? _rows.FirstOrDefault(r => _selected.Contains(r.SystemId)) : null;
        var (visible, enabled) = runner.Availability(metadata, current);
        return new TestAction(metadata, allowed, visible, enabled && PageActionRunner.IsEnabled(metadata, target));
    }

    private async Task<ActionTarget> TargetAsync(CancellationToken cancellationToken)
    {
        if (IsCard)
            return IsNew ? ActionTarget.None : ActionTarget.Record(Metadata.Table, Record.SystemId);
        if (_allMatching)
            return new ActionTarget(Filters, await _session.Tables.CountAsync(Metadata.Table, Filters, cancellationToken));
        return _selected.Count == 0 ? ActionTarget.None : ActionTarget.Rows(Metadata.Table, _selected);
    }

    // ---- Ayudas ----

    private (PageFieldLayout Layout, FieldMetadata Field) Find(string name, bool requireShown = true)
    {
        var (layout, field, shown) = Locate(name);
        if (requireShown && !shown)
            throw new DotFoundryTestException(DotFoundryTestErrors.FieldNotOnPage, $"'{field.Caption}' is hidden on '{Metadata.Caption}' for this row.");
        return (layout, field);
    }

    /// <summary>El campo de la página por su clave o su propiedad, y si se ve para la fila (su grupo y su Visible).</summary>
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

/// <summary>Cómo ve el usuario un campo de la ficha para la fila actual.</summary>
/// <summary>Una acción de la página tal como la pintaría la barra para la fila o la selección actual.</summary>
public sealed record TestAction(PageActionMetadata Metadata, bool IsAllowed, bool IsVisible, bool IsEnabled)
{
    public string Caption => Metadata.Caption;
}

public sealed record TestField(FieldMetadata Metadata, bool IsVisible, bool IsEditable)
{
    public string Caption => Metadata.Caption;
}
