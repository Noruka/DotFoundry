using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Notifications;

// Two kinds of notification. A page notification is a bar at the top of the page the user is working on: it does not stop
// them, it can offer buttons and, with an id, "Don't show again". A user notification is a message to someone, now or
// later: it waits in their inbox (the bell in the app bar) until they read it. See docs/sdk/notifications.md.

/// <summary>
/// A notice at the top of the page the user is working on, sent with <c>context.Notify</c> or
/// <see cref="Dialogs.Dialog.Notify"/>. It does not stop the code or the user. Without a user in front (the API, a job) it
/// is dropped.
/// </summary>
/// <example>
/// <code>
/// var notice = new PageNotification(message) { Id = "my.extension:over-budget", Record = project }
///     .WithAction(NotificationAction.ShowRecord(openCaption))
///     .WithAction(NotificationAction.Run&lt;RaiseBudget&gt;(raiseCaption));
/// Dialog.Notify(notice);
/// </code>
/// </example>
public sealed class PageNotification
{
    public PageNotification(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Message = message;
    }

    /// <summary>The text the user sees, already translated.</summary>
    public string Message { get; }

    /// <summary>A second line under the message, or null.</summary>
    public string? Detail { get; init; }

    /// <summary>
    /// A stable name for this kind of notice, unique in the environment: prefix it with the extension id
    /// (<c>northwind.projects:over-budget</c>). With an id, a later notice with the same id replaces the one shown,
    /// <see cref="Dialogs.Dialog.Recall"/> removes it, and the user can choose "Don't show again" (and undo it in
    /// "My settings"). Without one, each notice is shown and can only be closed.
    /// </summary>
    public string? Id
    {
        get => _id;
        init
        {
            if (value is not null && (string.IsNullOrWhiteSpace(value) || value.Length > MaxIdLength))
                throw new ArgumentException($"A notification id is a non-empty name of at most {MaxIdLength} characters.", nameof(Id));
            _id = value;
        }
    }

    private readonly string? _id;

    /// <summary>The longest <see cref="Id"/>.</summary>
    public const int MaxIdLength = 100;

    /// <summary>The record the notice is about, or null. <see cref="NotificationAction.ShowRecord"/> opens it.</summary>
    public TableEntity? Record { get; init; }

    /// <summary>Values a <see cref="NotificationAction.Run{THandler}"/> needs: plain text, never shown to the user.</summary>
    public IReadOnlyDictionary<string, string> Data { get; init; } = new Dictionary<string, string>();

    /// <summary>The buttons offered on the notice, in order.</summary>
    public IReadOnlyList<NotificationAction> Actions { get; init; } = [];

    /// <summary>A copy with <paramref name="action"/> added after the current buttons.</summary>
    public PageNotification WithAction(NotificationAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return Copy(Data, [.. Actions, action]);
    }

    /// <summary>A copy with <paramref name="key"/> set to <paramref name="value"/> in <see cref="Data"/>.</summary>
    public PageNotification WithData(string key, string value)
        => Copy(new Dictionary<string, string>(Data) { [key] = value }, Actions);

    private PageNotification Copy(IReadOnlyDictionary<string, string> data, IReadOnlyList<NotificationAction> actions)
        => new(Message) { Detail = Detail, Id = Id, Record = Record, Data = data, Actions = actions };

    public override string ToString() => Message;
}

/// <summary>A button on a <see cref="PageNotification"/>, with its caption.</summary>
public abstract class NotificationAction
{
    private protected NotificationAction(string caption)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caption);
        Caption = caption;
    }

    /// <summary>The button text, already translated.</summary>
    public string Caption { get; }

    /// <summary>Opens the notification's <see cref="PageNotification.Record"/> on its card.</summary>
    public static NotificationAction ShowRecord(string? caption = null) => new ShowRecordNotificationAction(caption ?? Globalization.Translations.T("Show record"));

    /// <summary>Opens <typeparamref name="TPage"/>: a list with <paramref name="filters"/> (field → filter), or a card for the notification's record.</summary>
    public static NotificationAction OpenPage<TPage>(string caption, IReadOnlyDictionary<string, string>? filters = null) where TPage : PageDefinition
        => new OpenPageNotificationAction(caption, typeof(TPage), filters);

    /// <summary>
    /// Runs <typeparamref name="THandler"/> when the user presses the button: in its own transaction and with the user's
    /// permissions. The page reloads afterwards.
    /// </summary>
    public static NotificationAction Run<THandler>(string caption) where THandler : INotificationHandler => new RunNotificationAction(caption, typeof(THandler));
}

/// <summary>Opens the notification's record (<see cref="NotificationAction.ShowRecord"/>).</summary>
public sealed class ShowRecordNotificationAction : NotificationAction
{
    internal ShowRecordNotificationAction(string caption) : base(caption) { }
}

/// <summary>Opens a page (<see cref="NotificationAction.OpenPage{TPage}"/>).</summary>
public sealed class OpenPageNotificationAction : NotificationAction
{
    internal OpenPageNotificationAction(string caption, Type pageType, IReadOnlyDictionary<string, string>? filters) : base(caption)
    {
        PageType = pageType;
        Filters = filters;
    }

    public Type PageType { get; }
    public IReadOnlyDictionary<string, string>? Filters { get; }
}

/// <summary>Runs a handler (<see cref="NotificationAction.Run{THandler}"/>).</summary>
public sealed class RunNotificationAction : NotificationAction
{
    internal RunNotificationAction(string caption, Type handlerType) : base(caption) => HandlerType = handlerType;

    /// <summary>The <see cref="INotificationHandler"/> class.</summary>
    public Type HandlerType { get; }
}

/// <summary>
/// What a notification button runs (<see cref="NotificationAction.Run{THandler}"/>): created through dependency injection
/// like a service, in its own unit of work and with the user's permissions plus the indirect ones the class declares. If
/// it throws, nothing it did is saved and the user sees the error on the notice.
/// </summary>
public interface INotificationHandler
{
    Task RunAsync(NotificationHandlerContext context);
}

/// <summary>What a notification handler receives: the notice, the data of its unit of work and the notice's record read again there.</summary>
public abstract class NotificationHandlerContext
{
    /// <summary>The notice whose button was pressed, with its <see cref="PageNotification.Data"/>.</summary>
    public abstract PageNotification Notification { get; }

    /// <summary>Queries and changes inside the handler's transaction.</summary>
    public abstract IDataContext Data { get; }

    public abstract CancellationToken CancellationToken { get; }

    /// <summary>The notice's record read again and tracked in the handler's unit of work; null if it has none or it no longer exists.</summary>
    public abstract Task<TableEntity?> RecordAsync();

    /// <summary><see cref="RecordAsync()"/> as <typeparamref name="TEntity"/>.</summary>
    public async Task<TEntity?> RecordAsync<TEntity>() where TEntity : TableEntity => (TEntity?)await RecordAsync();
}

/// <summary>
/// A message for a user's inbox (<see cref="INotifications.SendAsync(string, UserNotification, CancellationToken)"/>):
/// the text and, optionally, what opening it shows: a record's card or a page.
/// </summary>
public sealed class UserNotification
{
    public UserNotification(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Message = message;
    }

    /// <summary>The text, in the recipient's language: at most <see cref="MaxMessageLength"/> characters.</summary>
    public string Message { get; }

    /// <summary>A second line, or null: at most <see cref="MaxDetailLength"/> characters.</summary>
    public string? Detail { get; init; }

    /// <summary>The record the message is about: opening the message opens it on its card (or on <see cref="Page"/>).</summary>
    public TableEntity? Record { get; init; }

    /// <summary>
    /// The page opening the message shows: a list with <see cref="Filters"/>, or a card for <see cref="Record"/>. Null with
    /// a record: the record's card.
    /// </summary>
    public Type? Page { get; init; }

    /// <summary>Filters for a list <see cref="Page"/> (field → filter), as in its address.</summary>
    public IReadOnlyDictionary<string, string>? Filters { get; init; }

    /// <summary>The longest <see cref="Message"/>.</summary>
    public const int MaxMessageLength = 500;

    /// <summary>The longest <see cref="Detail"/>.</summary>
    public const int MaxDetailLength = 2000;
}

/// <summary>
/// The users' inboxes: the bell in the app bar shows how many unread messages a user has and lists them, newest first.
/// Injected into actions, page triggers, subscribers and jobs. A message is a row written <b>in the caller's
/// transaction</b>: if the work fails and rolls back, it is not delivered; once committed it reaches the recipient's open
/// tabs at once. Messages belong to the environment, with the company they were sent from: opening one opens it in that
/// company. They are deleted after <c>DotFoundry:Notifications:RetentionDays</c> days (90).
/// </summary>
public interface INotifications
{
    /// <summary>
    /// Sends <paramref name="notification"/> to the platform user with code <paramref name="userCode"/> (a
    /// <see cref="Tables.UserCodeAttribute"/> field) and returns its number. Throws <see cref="PlatformException"/> for a
    /// user that does not exist (<c>DF0571</c>), a text that is too long (<c>DF0572</c>) or a page that is not installed
    /// (<c>DF0573</c>).
    /// </summary>
    Task<int> SendAsync(string userCode, UserNotification notification, CancellationToken cancellationToken = default);

    /// <summary>Sends <paramref name="message"/>, about <paramref name="record"/> if given (opening it opens its card).</summary>
    Task<int> SendAsync(string userCode, string message, TableEntity? record = null, CancellationToken cancellationToken = default);
}

/// <summary>Notification error codes.</summary>
public static class NotificationErrors
{
    /// <summary>A notification button can no longer run: its extension or page is not installed, or its handler is not a handler.</summary>
    public const string ActionUnavailable = "DF0570";

    /// <summary>A user notification to a user code that does not exist.</summary>
    public const string UnknownUser = "DF0571";

    /// <summary>A user notification whose text or detail is too long.</summary>
    public const string TooLong = "DF0572";

    /// <summary>A user notification that opens a page that is not installed, or a card without a record.</summary>
    public const string InvalidPage = "DF0573";
}
