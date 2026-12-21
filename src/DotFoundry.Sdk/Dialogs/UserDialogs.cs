using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Dialogs;

/// <summary>
/// Questions to the user in the middle of code: yes or no, pick an option, pick rows from a list or review a record on
/// its card. The code waits for the answer and continues. Also notices at the top of the page (<see cref="Notify"/>),
/// which wait for nothing. Get it through injection (in an action, a page trigger, a subscriber) or with the static
/// <see cref="Dialog"/> class where there is no injection (a table's <c>OnInsertAsync</c>).
/// </summary>
/// <remarks>
/// Rules:
/// <list type="bullet">
/// <item>With no user present (the API, a job, a webhook) <see cref="GuiAllowed"/> is false and asking throws a
/// <see cref="PlatformException"/> that states the question (<c>DF0204</c>): check <see cref="GuiAllowed"/> first if
/// there is a reasonable default answer.</item>
/// <item>Do not ask after writing to the database inside the transaction (<c>DF0205</c>): the transaction would stay
/// open, with its locks, while the user decides. Ask before saving; in-memory changes to tracked rows do not count until
/// they are saved.</item>
/// <item>With no answer within ten minutes (<c>DotFoundry:Dialogs:Timeout</c>) or with the tab closed, the question
/// counts as cancelled: the action rolls back (<c>DF0206</c>).</item>
/// </list>
/// </remarks>
public interface IUserDialogs
{
    /// <summary>Whether a user is present who can answer.</summary>
    bool GuiAllowed { get; }

    /// <summary>
    /// Asks yes or no. <paramref name="defaultAnswer"/> is the focused button. Escape or closing the dialog means "No".
    /// </summary>
    Task<bool> ConfirmAsync(string question, bool defaultAnswer = true);

    /// <summary>
    /// Picks one of several options. Returns the chosen position (from 0), or null if the user cancels.
    /// <paramref name="defaultOption"/> is the one selected initially.
    /// </summary>
    Task<int?> StrMenuAsync(IReadOnlyList<string> options, int defaultOption = 0, string? instruction = null);

    /// <summary>Picks an enum value (with its translated captions), or null if the user cancels.</summary>
    Task<TEnum?> StrMenuAsync<TEnum>(string? instruction = null, TEnum? defaultValue = null) where TEnum : struct, Enum;

    /// <summary>
    /// Opens <typeparamref name="TPage"/> in a dialog to pick one row, with its search, filters and sort, and returns it
    /// read in the caller's unit of work, or null if the user cancels. <paramref name="filters"/> (field key → filter in
    /// filter syntax, <c>["Blocked"] = "No"</c>) are fixed: the user neither sees nor removes them.
    /// </summary>
    Task<TEntity?> LookupAsync<TPage, TEntity>(IReadOnlyDictionary<string, string>? filters = null)
        where TPage : ListPage<TEntity> where TEntity : TableEntity;

    /// <summary>
    /// Like <see cref="LookupAsync{TPage, TEntity}(IReadOnlyDictionary{string, string})"/> with the table's lookup list: <c>[Table(LookupPage = …)]</c>, its
    /// <c>DrillDownPage</c> or its first list.
    /// </summary>
    Task<TEntity?> LookupAsync<TEntity>(IReadOnlyDictionary<string, string>? filters = null) where TEntity : TableEntity;

    /// <summary>
    /// Opens <typeparamref name="TPage"/> in a dialog to pick several rows (with the selection checkboxes) and returns
    /// them read in the caller's unit of work; empty if the user cancels.
    /// </summary>
    Task<IReadOnlyList<TEntity>> LookupManyAsync<TPage, TEntity>(IReadOnlyDictionary<string, string>? filters = null)
        where TPage : ListPage<TEntity> where TEntity : TableEntity;

    /// <summary>Like <see cref="LookupManyAsync{TPage, TEntity}(IReadOnlyDictionary{string, string})"/> with the table's lookup list.</summary>
    Task<IReadOnlyList<TEntity>> LookupManyAsync<TEntity>(IReadOnlyDictionary<string, string>? filters = null) where TEntity : TableEntity;

    /// <summary>
    /// Opens <paramref name="record"/> on <typeparamref name="TPage"/> in a dialog and waits until it closes: true if the
    /// user pressed OK, which saves their changes; false if they cancelled, which discards them. The record must be
    /// saved and have no pending changes (<c>DF0583</c>); a record read with tracking is reloaded afterwards so the code
    /// sees what the user changed.
    /// </summary>
    Task<bool> RunModalAsync<TPage, TEntity>(TEntity record) where TPage : CardPage<TEntity> where TEntity : TableEntity;

    /// <summary>
    /// Opens <typeparamref name="TPage"/> in a dialog over the rows of a temporary table instead of the database, to pick
    /// one, with the page's columns, search, filters and sort; returns that row object of <paramref name="rows"/>, or null
    /// if the user cancels. The list is read-only. The page may be over a stored or a virtual table.
    /// </summary>
    Task<TEntity?> LookupAsync<TPage, TEntity>(TemporaryTable<TEntity> rows)
        where TPage : ListPage<TEntity> where TEntity : TableEntity;

    /// <summary>Like <see cref="LookupAsync{TPage, TEntity}(TemporaryTable{TEntity})"/> with the table's lookup list.</summary>
    Task<TEntity?> LookupAsync<TEntity>(TemporaryTable<TEntity> rows) where TEntity : TableEntity;

    /// <summary>
    /// Like <see cref="LookupAsync{TPage, TEntity}(TemporaryTable{TEntity})"/>, to pick several rows with the selection
    /// checkboxes; empty if the user cancels. Useful to review computed rows and choose which ones to process.
    /// </summary>
    Task<IReadOnlyList<TEntity>> LookupManyAsync<TPage, TEntity>(TemporaryTable<TEntity> rows)
        where TPage : ListPage<TEntity> where TEntity : TableEntity;

    /// <summary>
    /// Opens a progress window over the page (<see cref="IProgressDialog"/>) and goes on at once; close it with
    /// <c>using</c>. <paramref name="total"/> is the number of steps, 0 if unknown. With no user present it shows nothing.
    /// It asks nothing, so it works after writing too.
    /// </summary>
    IProgressDialog OpenProgress(string title, int total = 0);

    /// <summary>
    /// Shows <paramref name="notification"/> at the top of the user's page and goes on at once: it asks nothing and works
    /// after writing too. It stays even if the work then fails. Without a user in front (the API, a job) it is dropped.
    /// A notice with the same <see cref="Notifications.PageNotification.Id"/> replaces the one shown; one the user chose not
    /// to see again is not shown.
    /// </summary>
    void Notify(Notifications.PageNotification notification);

    /// <summary>Removes the notice with that <see cref="Notifications.PageNotification.Id"/> from the user's page, if it is shown.</summary>
    void Recall(string id);
}

/// <summary>
/// The <see cref="IUserDialogs"/> questions without injection, for code that has none (a table's <c>OnInsertAsync</c>,
/// a static method). They use the user of the current execution; outside one, <see cref="GuiAllowed"/> is false.
/// </summary>
public static class Dialog
{
    /// <summary>Provides the dialogs of the current execution; set by the runtime at startup.</summary>
    internal static Func<IUserDialogs?>? Resolver { get; set; }

    private static IUserDialogs Current => Resolver?.Invoke() ?? NoUserDialogs.Instance;

    /// <summary>Whether a user is present who can answer.</summary>
    public static bool GuiAllowed => Current.GuiAllowed;

    /// <inheritdoc cref="IUserDialogs.ConfirmAsync"/>
    public static Task<bool> ConfirmAsync(string question, bool defaultAnswer = true) => Current.ConfirmAsync(question, defaultAnswer);

    /// <inheritdoc cref="IUserDialogs.StrMenuAsync(IReadOnlyList{string}, int, string?)"/>
    public static Task<int?> StrMenuAsync(IReadOnlyList<string> options, int defaultOption = 0, string? instruction = null)
        => Current.StrMenuAsync(options, defaultOption, instruction);

    /// <inheritdoc cref="IUserDialogs.StrMenuAsync{TEnum}(string?, TEnum?)"/>
    public static Task<TEnum?> StrMenuAsync<TEnum>(string? instruction = null, TEnum? defaultValue = null) where TEnum : struct, Enum
        => Current.StrMenuAsync(instruction, defaultValue);

    /// <inheritdoc cref="IUserDialogs.LookupAsync{TPage, TEntity}(IReadOnlyDictionary{string, string})"/>
    public static Task<TEntity?> LookupAsync<TPage, TEntity>(IReadOnlyDictionary<string, string>? filters = null)
        where TPage : ListPage<TEntity> where TEntity : TableEntity
        => Current.LookupAsync<TPage, TEntity>(filters);

    /// <inheritdoc cref="IUserDialogs.LookupAsync{TEntity}(IReadOnlyDictionary{string, string})"/>
    public static Task<TEntity?> LookupAsync<TEntity>(IReadOnlyDictionary<string, string>? filters = null) where TEntity : TableEntity
        => Current.LookupAsync<TEntity>(filters);

    /// <inheritdoc cref="IUserDialogs.LookupManyAsync{TPage, TEntity}(IReadOnlyDictionary{string, string})"/>
    public static Task<IReadOnlyList<TEntity>> LookupManyAsync<TPage, TEntity>(IReadOnlyDictionary<string, string>? filters = null)
        where TPage : ListPage<TEntity> where TEntity : TableEntity
        => Current.LookupManyAsync<TPage, TEntity>(filters);

    /// <inheritdoc cref="IUserDialogs.LookupManyAsync{TEntity}(IReadOnlyDictionary{string, string})"/>
    public static Task<IReadOnlyList<TEntity>> LookupManyAsync<TEntity>(IReadOnlyDictionary<string, string>? filters = null) where TEntity : TableEntity
        => Current.LookupManyAsync<TEntity>(filters);

    /// <inheritdoc cref="IUserDialogs.RunModalAsync{TPage, TEntity}"/>
    public static Task<bool> RunModalAsync<TPage, TEntity>(TEntity record) where TPage : CardPage<TEntity> where TEntity : TableEntity
        => Current.RunModalAsync<TPage, TEntity>(record);

    /// <inheritdoc cref="IUserDialogs.LookupAsync{TPage, TEntity}(TemporaryTable{TEntity})"/>
    public static Task<TEntity?> LookupAsync<TPage, TEntity>(TemporaryTable<TEntity> rows)
        where TPage : ListPage<TEntity> where TEntity : TableEntity
        => Current.LookupAsync<TPage, TEntity>(rows);

    /// <inheritdoc cref="IUserDialogs.LookupAsync{TEntity}(TemporaryTable{TEntity})"/>
    public static Task<TEntity?> LookupAsync<TEntity>(TemporaryTable<TEntity> rows) where TEntity : TableEntity
        => Current.LookupAsync(rows);

    /// <inheritdoc cref="IUserDialogs.LookupManyAsync{TPage, TEntity}(TemporaryTable{TEntity})"/>
    public static Task<IReadOnlyList<TEntity>> LookupManyAsync<TPage, TEntity>(TemporaryTable<TEntity> rows)
        where TPage : ListPage<TEntity> where TEntity : TableEntity
        => Current.LookupManyAsync<TPage, TEntity>(rows);

    /// <inheritdoc cref="IUserDialogs.OpenProgress"/>
    public static IProgressDialog OpenProgress(string title, int total = 0) => Current.OpenProgress(title, total);

    /// <inheritdoc cref="IUserDialogs.Notify"/>
    public static void Notify(Notifications.PageNotification notification) => Current.Notify(notification);

    /// <inheritdoc cref="IUserDialogs.Recall"/>
    public static void Recall(string id) => Current.Recall(id);
}

/// <summary>Error codes of user dialogs.</summary>
public static class DialogErrors
{
    /// <summary>A question was asked with no user present (the API, a job).</summary>
    public const string NoUser = "DF0204";

    /// <summary>A question was asked after writing to the database inside the transaction.</summary>
    public const string AfterWrite = "DF0205";

    /// <summary>The question got no answer (timeout or closed tab).</summary>
    public const string NoAnswer = "DF0206";

    /// <summary>The page to pick from or to open is not installed in the environment or is not over a stored table.</summary>
    public const string InvalidDialogPage = "DF0581";

    /// <summary>A lookup filter names a field the page's table does not have.</summary>
    public const string UnknownLookupField = "DF0582";

    /// <summary>A record opened on a modal card is new or has unsaved changes.</summary>
    public const string UnsavedModalRecord = "DF0583";

    /// <summary>The user is not allowed to open the page of a lookup or a modal card.</summary>
    public const string DialogPageDenied = "DF0584";

    /// <summary>The user pressed Cancel on a progress window (<see cref="IProgressDialog"/>).</summary>
    public const string ProgressCancelled = "DF0644";
}

/// <summary>No user present: every question throws, stating what was asked.</summary>
internal sealed class NoUserDialogs : IUserDialogs
{
    public static readonly NoUserDialogs Instance = new();

    public bool GuiAllowed => false;

    public Task<bool> ConfirmAsync(string question, bool defaultAnswer = true) => throw Fail(question);

    public Task<int?> StrMenuAsync(IReadOnlyList<string> options, int defaultOption = 0, string? instruction = null)
        => throw Fail(instruction ?? string.Join(", ", options));

    public Task<TEnum?> StrMenuAsync<TEnum>(string? instruction = null, TEnum? defaultValue = null) where TEnum : struct, Enum
        => throw Fail(instruction ?? typeof(TEnum).Name);

    public Task<TEntity?> LookupAsync<TPage, TEntity>(IReadOnlyDictionary<string, string>? filters = null)
        where TPage : ListPage<TEntity> where TEntity : TableEntity
        => throw Fail(typeof(TPage).Name);

    public Task<TEntity?> LookupAsync<TEntity>(IReadOnlyDictionary<string, string>? filters = null) where TEntity : TableEntity
        => throw Fail(typeof(TEntity).Name);

    public Task<IReadOnlyList<TEntity>> LookupManyAsync<TPage, TEntity>(IReadOnlyDictionary<string, string>? filters = null)
        where TPage : ListPage<TEntity> where TEntity : TableEntity
        => throw Fail(typeof(TPage).Name);

    public Task<IReadOnlyList<TEntity>> LookupManyAsync<TEntity>(IReadOnlyDictionary<string, string>? filters = null) where TEntity : TableEntity
        => throw Fail(typeof(TEntity).Name);

    public Task<bool> RunModalAsync<TPage, TEntity>(TEntity record) where TPage : CardPage<TEntity> where TEntity : TableEntity
        => throw Fail(typeof(TPage).Name);

    public Task<TEntity?> LookupAsync<TPage, TEntity>(TemporaryTable<TEntity> rows)
        where TPage : ListPage<TEntity> where TEntity : TableEntity
        => throw Fail(typeof(TPage).Name);

    public Task<TEntity?> LookupAsync<TEntity>(TemporaryTable<TEntity> rows) where TEntity : TableEntity
        => throw Fail(typeof(TEntity).Name);

    public Task<IReadOnlyList<TEntity>> LookupManyAsync<TPage, TEntity>(TemporaryTable<TEntity> rows)
        where TPage : ListPage<TEntity> where TEntity : TableEntity
        => throw Fail(typeof(TPage).Name);

    public IProgressDialog OpenProgress(string title, int total = 0) => new ProgressDialog(title, total);

    public void Notify(Notifications.PageNotification notification) => ArgumentNullException.ThrowIfNull(notification);

    public void Recall(string id) { }

    internal static PlatformException Fail(string question)
        => new(Globalization.Translations.T("This needs an answer from a user and there is none: {0} ({1})", question, DialogErrors.NoUser));
}
