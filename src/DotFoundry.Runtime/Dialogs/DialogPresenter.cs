using DotFoundry.Data.Querying;
using DotFoundry.Dialogs;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tables;
using Microsoft.EntityFrameworkCore;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Dialogs;

/// <summary>How a question is shown: implemented by the circuit's (Blazor) UI.</summary>
public interface IDialogSurface
{
    /// <summary>Yes or no; false if the user closes the dialog. Canceled with <paramref name="cancellationToken"/>.</summary>
    Task<bool> ConfirmAsync(string question, bool defaultAnswer, CancellationToken cancellationToken);

    /// <summary>The chosen position, or null if canceled.</summary>
    Task<int?> MenuAsync(IReadOnlyList<string> options, int defaultOption, string? instruction, CancellationToken cancellationToken);

    /// <summary>
    /// The <see cref="TableEntity.SystemId"/> of the rows picked in the list <paramref name="page"/> (one unless
    /// <paramref name="many"/>), or null if canceled. <paramref name="filters"/> are fixed: the user cannot remove them.
    /// </summary>
    Task<IReadOnlyList<Guid>?> PickAsync(PageMetadata page, IReadOnlyList<ListFilter> filters, bool many, CancellationToken cancellationToken);

    /// <summary>
    /// Shows the saved row <paramref name="systemId"/> on the card <paramref name="page"/>: true if the user closed it
    /// with OK and their changes were saved, false if canceled (their changes are discarded).
    /// </summary>
    Task<bool> RunModalAsync(PageMetadata page, Guid systemId, CancellationToken cancellationToken);

    /// <summary>
    /// Like <see cref="PickAsync"/>, over rows in memory (a temporary table) instead of the database: the
    /// <see cref="TableEntity.SystemId"/> of the picked rows, or null if canceled. The list is read-only.
    /// </summary>
    Task<IReadOnlyList<Guid>?> PickTemporaryAsync(PageMetadata page, IReadOnlyList<TableEntity> rows, bool many, CancellationToken cancellationToken);

    /// <summary>
    /// Shows <paramref name="progress"/> over the page until it closes; returns at once. Cancel on the window calls
    /// <see cref="ProgressDialog.Cancel"/>.
    /// </summary>
    void ShowProgress(ProgressDialog progress);
}

/// <summary>
/// A scope's question presenter: in the Blazor circuit the UI attaches its surface (<see cref="Attach"/>) and then there
/// is a user who answers; in an API request, a job or a test without a surface there is none
/// (<see cref="IUserDialogs.GuiAllowed"/> is false).
/// </summary>
public sealed class DialogPresenter
{
    /// <summary>The attached surface, or null.</summary>
    public IDialogSurface? Surface { get; private set; }

    /// <summary>The UI attaches its surface; disposing the result detaches it.</summary>
    public IDisposable Attach(IDialogSurface surface)
    {
        Surface = surface;
        return new Detach(this, surface);
    }

    private sealed class Detach(DialogPresenter presenter, IDialogSurface surface) : IDisposable
    {
        public void Dispose()
        {
            if (ReferenceEquals(presenter.Surface, surface)) presenter.Surface = null;
        }
    }

    /// <summary>
    /// Page notifications sent in this scope (<see cref="IUserDialogs.Notify"/>), for whoever shows them: the UI's
    /// notification bar or the test kit. They need no surface: with nobody listening they are dropped.
    /// </summary>
    public event Action<DotFoundry.Notifications.PageNotification>? Notified;

    /// <summary>A notice recalled by id (<see cref="IUserDialogs.Recall"/>).</summary>
    public event Action<string>? Recalled;

    public void Notify(DotFoundry.Notifications.PageNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        Notified?.Invoke(notification);
    }

    public void Recall(string id)
    {
        if (!string.IsNullOrWhiteSpace(id)) Recalled?.Invoke(id);
    }
}

/// <summary>
/// User questions during an execution (<see cref="IUserDialogs"/>): applies the rules (no user, after writing, timeout)
/// and passes the question to the presenter's surface. Lookups and modal cards also check the page (<c>DF0581</c>–<c>DF0584</c>)
/// and read the result in <paramref name="db"/>, the caller's unit of work; <paramref name="canOpen"/> is the user's
/// permission to open a page. <paramref name="track"/> receives each progress window opened, so that whoever runs the code
/// closes it when the code ends.
/// </summary>
public sealed class RuntimeUserDialogs(Data.PlatformDbContext? db, DialogPresenter? presenter, TimeSpan timeout, CancellationToken cancellationToken = default,
    Func<PageMetadata, bool>? canOpen = null, Action<IDisposable>? track = null) : IUserDialogs
{
    public bool GuiAllowed => presenter?.Surface is not null;

    public void Notify(DotFoundry.Notifications.PageNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        presenter?.Notify(notification);
    }

    public void Recall(string id) => presenter?.Recall(id);

    public async Task<bool> ConfirmAsync(string question, bool defaultAnswer = true)
    {
        var surface = Check(question);
        return await AskAsync(question, token => surface.ConfirmAsync(question, defaultAnswer, token));
    }

    public async Task<int?> StrMenuAsync(IReadOnlyList<string> options, int defaultOption = 0, string? instruction = null)
    {
        if (options.Count == 0) throw new ArgumentException("A menu needs at least one option.", nameof(options));
        var question = instruction ?? string.Join(", ", options);
        var surface = Check(question);
        return await AskAsync(question, token => surface.MenuAsync(options, Math.Clamp(defaultOption, 0, options.Count - 1), instruction, token));
    }

    public async Task<TEnum?> StrMenuAsync<TEnum>(string? instruction = null, TEnum? defaultValue = null) where TEnum : struct, Enum
    {
        var values = Enum.GetValues<TEnum>();
        var captions = values.Select(v => Caption(v)).ToList();
        var chosen = await StrMenuAsync(captions, defaultValue is { } d ? Math.Max(0, Array.IndexOf(values, d)) : 0, instruction);
        return chosen is { } index ? values[index] : null;
    }

    public async Task<TEntity?> LookupAsync<TPage, TEntity>(IReadOnlyDictionary<string, string>? filters = null)
        where TPage : ListPage<TEntity> where TEntity : TableEntity
        => (await PickAsync<TEntity>(typeof(TPage), filters, many: false)).FirstOrDefault();

    public async Task<TEntity?> LookupAsync<TEntity>(IReadOnlyDictionary<string, string>? filters = null) where TEntity : TableEntity
        => (await PickAsync<TEntity>(null, filters, many: false)).FirstOrDefault();

    public Task<IReadOnlyList<TEntity>> LookupManyAsync<TPage, TEntity>(IReadOnlyDictionary<string, string>? filters = null)
        where TPage : ListPage<TEntity> where TEntity : TableEntity
        => PickAsync<TEntity>(typeof(TPage), filters, many: true);

    public Task<IReadOnlyList<TEntity>> LookupManyAsync<TEntity>(IReadOnlyDictionary<string, string>? filters = null) where TEntity : TableEntity
        => PickAsync<TEntity>(null, filters, many: true);

    public async Task<bool> RunModalAsync<TPage, TEntity>(TEntity record) where TPage : CardPage<TEntity> where TEntity : TableEntity
    {
        ArgumentNullException.ThrowIfNull(record);
        var context = Context();
        var page = DialogPage(context, typeof(TPage), typeof(TEntity));
        var entry = context.Entry(record);
        if (record.SystemId == Guid.Empty || entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            throw new PlatformException(T("Save {0} before opening it on {1}: the card shows what is in the database.", page.Table.Caption, page.Caption) + $" ({DialogErrors.UnsavedModalRecord})");
        var surface = Check(page.Caption);
        var ok = await AskAsync(page.Caption, token => surface.RunModalAsync(page, record.SystemId, token));
        // What the user saved was committed in the card's own unit of work: the caller's copy is read again.
        if (ok && entry.State == EntityState.Unchanged)
            await entry.ReloadAsync(cancellationToken);
        return ok;
    }

    public async Task<TEntity?> LookupAsync<TPage, TEntity>(TemporaryTable<TEntity> rows)
        where TPage : ListPage<TEntity> where TEntity : TableEntity
        => (await PickTemporaryAsync(typeof(TPage), rows, many: false)).FirstOrDefault();

    public async Task<TEntity?> LookupAsync<TEntity>(TemporaryTable<TEntity> rows) where TEntity : TableEntity
        => (await PickTemporaryAsync(null, rows, many: false)).FirstOrDefault();

    public Task<IReadOnlyList<TEntity>> LookupManyAsync<TPage, TEntity>(TemporaryTable<TEntity> rows)
        where TPage : ListPage<TEntity> where TEntity : TableEntity
        => PickTemporaryAsync(typeof(TPage), rows, many: true);

    public IProgressDialog OpenProgress(string title, int total = 0)
    {
        var progress = new ProgressDialog(title, total);
        track?.Invoke(progress);
        // No user: the same code runs (a job, the API) and the window is simply not shown.
        presenter?.Surface?.ShowProgress(progress);
        return progress;
    }

    private async Task<IReadOnlyList<TEntity>> PickTemporaryAsync<TEntity>(Type? pageType, TemporaryTable<TEntity> rows, bool many) where TEntity : TableEntity
    {
        ArgumentNullException.ThrowIfNull(rows);
        var metadata = Context().Metadata;
        var page = pageType is not null
            ? metadata.Pages.FirstOrDefault(p => p.ClrType == pageType)
            : metadata.FindTable(typeof(TEntity)) is { } table ? metadata.LookupPageFor(table) : null;
        if (page is null || page.Table.ClrType != typeof(TEntity) || page.Table.IsQuery || page.Kind != PageKind.List)
            throw new PlatformException(T("{0} cannot show temporary rows: it is not an installed list over {1}.", pageType?.Name ?? typeof(TEntity).Name, typeof(TEntity).Name) + $" ({DialogErrors.InvalidDialogPage})");
        if (canOpen is not null && !canOpen(page))
            throw new PlatformException(T("You do not have permission to open {0}.", page.Caption) + $" ({DialogErrors.DialogPageDenied})");
        var question = T("Select {0}", page.Table.Caption.ToLowerInvariant());
        var surface = Check(question);
        var snapshot = rows.ToList();
        var picked = await AskAsync(question, token => surface.PickTemporaryAsync(page, snapshot, many, token));
        if (picked is not { Count: > 0 }) return [];
        return [.. picked.Distinct().Select(id => snapshot.FirstOrDefault(row => row.SystemId == id)).OfType<TEntity>()];
    }

    private async Task<IReadOnlyList<TEntity>> PickAsync<TEntity>(Type? pageType, IReadOnlyDictionary<string, string>? filters, bool many) where TEntity : TableEntity
    {
        var context = Context();
        var page = pageType is not null
            ? DialogPage(context, pageType, typeof(TEntity))
            : context.Metadata.FindTable(typeof(TEntity)) is { } table && context.Metadata.LookupPageFor(table) is { } lookup
                ? DialogPage(context, lookup.ClrType, typeof(TEntity))
                : throw new PlatformException(T("{0} has no list to pick from.", typeof(TEntity).Name) + $" ({DialogErrors.InvalidDialogPage})");
        var fixedFilters = (filters ?? new Dictionary<string, string>()).Select(filter =>
                page.Table.Fields.FirstOrDefault(f => f.Key == filter.Key) is { } field
                    ? ListFilter.Of(field.Key, filter.Value)
                    : throw new PlatformException(T("{0} has no field {1} to filter on.", page.Table.Caption, filter.Key) + $" ({DialogErrors.UnknownLookupField})"))
            .ToList();
        var question = T("Select {0}", page.Table.Caption.ToLowerInvariant());
        var surface = Check(question);
        var picked = await AskAsync(question, token => surface.PickAsync(page, fixedFilters, many, token));
        if (picked is not { Count: > 0 }) return [];
        var ids = picked.Distinct().ToList();
        var rows = await context.Data.Query<TEntity>().Where(row => ids.Contains(row.SystemId)).ToListAsync(cancellationToken);
        return [.. ids.Select(id => rows.FirstOrDefault(row => row.SystemId == id)).OfType<TEntity>()];
    }

    private Data.PlatformDbContext Context()
        => db ?? throw new InvalidOperationException("Lookups and modal cards need the caller's unit of work.");

    /// <summary>The installed page of that type, over that stored table, which the user can open.</summary>
    private PageMetadata DialogPage(Data.PlatformDbContext context, Type pageType, Type entityType)
    {
        var page = context.Metadata.Pages.FirstOrDefault(p => p.ClrType == pageType);
        if (page is null || page.Table.ClrType != entityType || page.Table.IsVirtual || page.Table.IsQuery)
            throw new PlatformException(T("{0} cannot be opened from code: it is not an installed page over a stored table.", pageType.Name) + $" ({DialogErrors.InvalidDialogPage})");
        if (canOpen is not null && !canOpen(page))
            throw new PlatformException(T("You do not have permission to open {0}.", page.Caption) + $" ({DialogErrors.DialogPageDenied})");
        return page;
    }

    /// <summary>An enum value's caption: its translated <c>[Caption]</c>, or its name.</summary>
    private static string Caption<TEnum>(TEnum value) where TEnum : struct, Enum
    {
        var member = typeof(TEnum).GetField(value.ToString());
        var caption = member is null ? null : System.Reflection.CustomAttributeExtensions.GetCustomAttribute<CaptionAttribute>(member);
        return caption is null ? value.ToString() : Of(typeof(TEnum).Assembly, caption.Key);
    }

    private IDialogSurface Check(string question)
    {
        if (presenter?.Surface is not { } surface)
            throw NoUserDialogs.Fail(question);
        if (db?.WroteInTransaction == true)
            throw new PlatformException(T("Ask before saving: the question '{0}' comes after changes were written to the database, which would stay locked while the user decides. ({1})", question, DialogErrors.AfterWrite));
        return surface;
    }

    private async Task<TAnswer> AskAsync<TAnswer>(string question, Func<CancellationToken, Task<TAnswer>> ask)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            return await ask(limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PlatformException(T("The question '{0}' was not answered, so nothing was done. ({1})", question, DialogErrors.NoAnswer));
        }
    }
}
