using DotFoundry.Extensions;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>
/// What an action receives from the runtime: the data of its unit of work, who runs it, and the means to notify the user
/// or open another page when it finishes. Built by the runtime; business code only consumes it.
/// </summary>
public abstract class ActionContext : DotFoundry.Dialogs.IUserDialogs
{
    private readonly List<string> _messages = [];
    private readonly List<PageOpenRequest> _opens = [];
    private readonly List<ActionDialog> _dialogs = [];

    protected ActionContext(IDataContext data, ICurrentUser user, int selectedCount, CancellationToken cancellationToken)
    {
        Data = data;
        User = user;
        SelectedCount = selectedCount;
        CancellationToken = cancellationToken;
    }

    /// <summary>Queries and changes inside the action's transaction.</summary>
    public IDataContext Data { get; }

    public ICurrentUser User { get; }

    /// <summary>How many rows the action covers (0 for a page action).</summary>
    public int SelectedCount { get; }

    public CancellationToken CancellationToken { get; }

    /// <summary>Whether a user is present who can answer a question (not in the API or a job).</summary>
    public bool GuiAllowed => DotFoundry.Dialogs.Dialog.GuiAllowed;

    /// <summary>
    /// Asks yes or no in the middle of the action and waits for the answer. Ask before saving anything: after writing to
    /// the database, questions are not allowed (<c>DF0205</c>). See <see cref="DotFoundry.Dialogs.IUserDialogs"/>.
    /// </summary>
    public Task<bool> ConfirmAsync(string question, bool defaultAnswer = true) => DotFoundry.Dialogs.Dialog.ConfirmAsync(question, defaultAnswer);

    /// <summary>Picks an option in the middle of the action: the chosen position, or null if cancelled.</summary>
    public Task<int?> StrMenuAsync(IReadOnlyList<string> options, int defaultOption = 0, string? instruction = null) => DotFoundry.Dialogs.Dialog.StrMenuAsync(options, defaultOption, instruction);

    /// <summary>Picks an enum value in the middle of the action, or null if cancelled.</summary>
    public Task<TEnum?> StrMenuAsync<TEnum>(string? instruction = null, TEnum? defaultValue = null) where TEnum : struct, Enum => DotFoundry.Dialogs.Dialog.StrMenuAsync(instruction, defaultValue);

    /// <summary>
    /// Opens a list in a dialog to pick one row in the middle of the action: the row, read in the action's unit of work,
    /// or null if cancelled. Ask before saving anything (<c>DF0205</c>). See <see cref="DotFoundry.Dialogs.IUserDialogs.LookupAsync{TPage, TEntity}(IReadOnlyDictionary{string, string})"/>.
    /// </summary>
    public Task<TEntity?> LookupAsync<TPage, TEntity>(IReadOnlyDictionary<string, string>? filters = null)
        where TPage : ListPage<TEntity> where TEntity : TableEntity => DotFoundry.Dialogs.Dialog.LookupAsync<TPage, TEntity>(filters);

    /// <summary>Picks one row from the table's lookup list, or null if cancelled.</summary>
    public Task<TEntity?> LookupAsync<TEntity>(IReadOnlyDictionary<string, string>? filters = null) where TEntity : TableEntity
        => DotFoundry.Dialogs.Dialog.LookupAsync<TEntity>(filters);

    /// <summary>Picks several rows from a list; empty if cancelled.</summary>
    public Task<IReadOnlyList<TEntity>> LookupManyAsync<TPage, TEntity>(IReadOnlyDictionary<string, string>? filters = null)
        where TPage : ListPage<TEntity> where TEntity : TableEntity => DotFoundry.Dialogs.Dialog.LookupManyAsync<TPage, TEntity>(filters);

    /// <summary>Picks several rows from the table's lookup list; empty if cancelled.</summary>
    public Task<IReadOnlyList<TEntity>> LookupManyAsync<TEntity>(IReadOnlyDictionary<string, string>? filters = null) where TEntity : TableEntity
        => DotFoundry.Dialogs.Dialog.LookupManyAsync<TEntity>(filters);

    /// <summary>
    /// Opens a saved record on a card in a dialog and waits: true if the user pressed OK (their changes are saved and the
    /// record reloaded), false if they cancelled. See <see cref="DotFoundry.Dialogs.IUserDialogs.RunModalAsync{TPage, TEntity}"/>.
    /// </summary>
    public Task<bool> RunModalAsync<TPage, TEntity>(TEntity record) where TPage : CardPage<TEntity> where TEntity : TableEntity
        => DotFoundry.Dialogs.Dialog.RunModalAsync<TPage, TEntity>(record);

    /// <summary>Picks one row from rows computed in memory, shown on a list in a dialog; null if cancelled.</summary>
    public Task<TEntity?> LookupAsync<TPage, TEntity>(TemporaryTable<TEntity> rows)
        where TPage : ListPage<TEntity> where TEntity : TableEntity => DotFoundry.Dialogs.Dialog.LookupAsync<TPage, TEntity>(rows);

    /// <summary>Picks one row from rows computed in memory, shown on the table's lookup list; null if cancelled.</summary>
    public Task<TEntity?> LookupAsync<TEntity>(TemporaryTable<TEntity> rows) where TEntity : TableEntity => DotFoundry.Dialogs.Dialog.LookupAsync(rows);

    /// <summary>Picks several rows from rows computed in memory; empty if cancelled.</summary>
    public Task<IReadOnlyList<TEntity>> LookupManyAsync<TPage, TEntity>(TemporaryTable<TEntity> rows)
        where TPage : ListPage<TEntity> where TEntity : TableEntity => DotFoundry.Dialogs.Dialog.LookupManyAsync<TPage, TEntity>(rows);

    /// <summary>
    /// Opens a progress window over the page while the action runs; close it with <c>using</c>. See
    /// <see cref="DotFoundry.Dialogs.IUserDialogs.OpenProgress"/>.
    /// </summary>
    public DotFoundry.Dialogs.IProgressDialog OpenProgress(string title, int total = 0) => DotFoundry.Dialogs.Dialog.OpenProgress(title, total);

    /// <summary>Text the UI shows the user when the action succeeds (a notification).</summary>
    public void Message(string text) => _messages.Add(text);

    /// <summary>
    /// Shows a notice at the top of the user's page at once, with buttons if it has any, and goes on: unlike
    /// <see cref="Message"/>, it appears even if the action then fails. See <see cref="DotFoundry.Dialogs.IUserDialogs.Notify"/>.
    /// </summary>
    public void Notify(DotFoundry.Notifications.PageNotification notification) => DotFoundry.Dialogs.Dialog.Notify(notification);

    /// <summary>Removes the notice with that id from the user's page. See <see cref="DotFoundry.Dialogs.IUserDialogs.Recall"/>.</summary>
    public void Recall(string id) => DotFoundry.Dialogs.Dialog.Recall(id);

    /// <summary>Opens a page on top of the current one when done: a list, or a card for the given row (a new one if null).</summary>
    public void Open<TPage>(TableEntity? record = null) where TPage : PageDefinition => Open(typeof(TPage), record?.SystemId);

    /// <summary>Same as <see cref="Open{TPage}(TableEntity)"/>, with the page type at run time.</summary>
    public void Open(Type pageType, Guid? systemId = null) => _opens.Add(new PageOpenRequest(pageType, systemId));

    /// <summary>
    /// Opens a filtered list or diagram when done: field (property name) → filter in filter syntax. The filters go in the
    /// address and the user sees them and can remove them:
    /// <c>context.OpenFiltered&lt;FlowDesigner&gt;(new() { ["FlowCode"] = flow.Code })</c> shows a single flow.
    /// </summary>
    public void OpenFiltered<TPage>(Dictionary<string, string> filters) where TPage : PageDefinition => _opens.Add(new PageOpenRequest(typeof(TPage), null) { Filters = filters });

    /// <summary>
    /// Opens the card of a new row with preset values (property name → value) when done, like a new card from a subpage:
    /// an environment's "Copy" opens the new environment with the source and type filled in. The row is not inserted until
    /// the user completes the card.
    /// </summary>
    public void OpenNew<TPage>(IReadOnlyDictionary<string, object?> defaults) where TPage : PageDefinition => _opens.Add(new PageOpenRequest(typeof(TPage), null, defaults));

    /// <summary>
    /// Opens an address when done: a page outside the platform (the Hangfire dashboard), another environment or an external
    /// website. An address on another site opens in a new tab.
    /// </summary>
    public void Hyperlink(string url) => Link = url;

    /// <summary>
    /// Shows a dialog when done with text the user can read in full and copy: a secret shown only once, a report. For a
    /// short notice, <see cref="Message"/> is enough.
    /// </summary>
    public void Show(string caption, string text) => _dialogs.Add(new ActionDialog(caption, text));

    /// <summary>
    /// Delivers a file to the browser when done: an Excel or CSV export, a ZIP. One per action (put several in a ZIP;
    /// another call replaces it). It is not stored: the runtime keeps it in memory for a few minutes for a single download
    /// by the user who ran the action. For a file that stays with a record, use <c>IFileStorage</c>.
    /// </summary>
    public void Download(string fileName, string contentType, byte[] content) => DownloadFile = new ActionFile(fileName, contentType, content);

    /// <summary>The file the action asked to download, or null.</summary>
    public ActionFile? DownloadFile { get; private set; }

    /// <summary>The address the action asked to open, or null.</summary>
    public string? Link { get; private set; }

    /// <summary>The dialogs the action asked to show.</summary>
    public IReadOnlyList<ActionDialog> Dialogs => _dialogs;

    /// <summary>What the action asked to show; the UI reads it when done.</summary>
    public IReadOnlyList<string> Messages => _messages;

    /// <summary>The pages the action asked to open; the UI stacks them when done.</summary>
    public IReadOnlyList<PageOpenRequest> Opens => _opens;
}

/// <summary>The context typed with the page's table.</summary>
public sealed class ActionContext<TEntity> : ActionContext where TEntity : TableEntity
{
    public ActionContext(IDataContext data, ICurrentUser user, TEntity? record, IQueryable<TEntity> selected, int selectedCount, CancellationToken cancellationToken)
        : base(data, user, selectedCount, cancellationToken)
    {
        Record = record;
        Selected = selected;
    }

    /// <summary>
    /// The current row, tracked: on a card, the one shown (already saved); on a list, the only selected one. Null for a page
    /// action or with several rows selected. Changes made to it are saved when the action finishes.
    /// </summary>
    public TEntity? Record { get; }

    /// <summary>
    /// The rows the action works on: the list selection (if the user chose "all matching", every row matching the filters,
    /// even those not on screen) or the card's row. It is a query: it can be enumerated, counted or refined with LINQ, and
    /// the entities it returns are tracked.
    /// </summary>
    public IQueryable<TEntity> Selected { get; }

    /// <summary>
    /// In a worksheet (<see cref="WorksheetPage{TLine}"/>): all lines of the open batch (and of the user, with
    /// <c>PerUser</c>), whether selected or on screen or not; what "Post" processes. Outside a worksheet, no rows. It is a
    /// query: the entities it returns are tracked, so deleting or changing them is saved when the action finishes.
    /// </summary>
    public IQueryable<TEntity> Batch { get; init; } = Enumerable.Empty<TEntity>().AsQueryable();

    /// <summary>In a worksheet with batches, the key of the open batch; null otherwise.</summary>
    public string? BatchKey { get; init; }
}

/// <summary>Request to open a page when an action finishes; for a new card, <see cref="Defaults"/> fills in the row.</summary>
public sealed record PageOpenRequest(Type PageType, Guid? SystemId, IReadOnlyDictionary<string, object?>? Defaults = null)
{
    /// <summary>The filters a list or diagram opens with (field → filter), or null.</summary>
    public IReadOnlyDictionary<string, string>? Filters { get; init; }
}

/// <summary>A text the action asked to show in a dialog (<see cref="ActionContext.Show"/>).</summary>
public sealed record ActionDialog(string Caption, string Text);

/// <summary>
/// The file the user picks when running an action that takes it as a parameter: the UI asks for it before running
/// (<see cref="PageActionAttribute.Accept"/>, <see cref="PageActionAttribute.MaxFileSize"/>) and the action receives the
/// name, type and content. Without a file, the action does not run.
/// </summary>
public sealed record ActionFile(string Name, string ContentType, byte[] Content)
{
    public Stream OpenRead() => new MemoryStream(Content, writable: false);
}
