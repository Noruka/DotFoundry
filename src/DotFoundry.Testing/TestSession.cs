using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Events;
using DotFoundry.Extensions;
using DotFoundry.Jobs;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Security;
using DotFoundry.Tables;

namespace DotFoundry.Testing;

/// <summary>
/// A test session: a user with their permissions in a company of the environment, like a person's session in the web
/// app. Everything it does (data, events, jobs, pages) goes through the same services as the platform: table triggers,
/// subscribers, permissions, the <c>%me</c> filter and the extensions' services.
/// </summary>
public sealed class TestSession : IAsyncDisposable
{
    private readonly AsyncServiceScope _scope;

    private readonly List<DotFoundry.Notifications.PageNotification> _notifications = [];

    internal TestSession(DotFoundryTestEnvironment environment, AsyncServiceScope scope, TestIdentity identity, string company)
    {
        Environment = environment;
        _scope = scope;
        User = identity.User;
        Permissions = identity.Permissions;
        Company = company;
        // Page notices need no user in front: the session keeps them as the page would show them.
        var presenter = Services.GetRequiredService<DotFoundry.Runtime.Dialogs.DialogPresenter>();
        presenter.Notified += notification =>
        {
            if (notification.Id is { } id) _notifications.RemoveAll(n => n.Id == id);
            _notifications.Add(notification);
        };
        presenter.Recalled += id => _notifications.RemoveAll(n => n.Id == id);
    }

    public DotFoundryTestEnvironment Environment { get; }

    /// <summary>The session user (<see cref="TestUser"/>).</summary>
    public ICurrentUser User { get; }

    /// <summary>The session's effective permissions: those of its sets, or all of them.</summary>
    public IPermissions Permissions { get; }

    public string Company { get; }

    /// <summary>
    /// The platform services in the session scope (<c>TableService</c>, <c>PageActionRunner</c>…), for what the kit
    /// does not cover.
    /// </summary>
    public IServiceProvider Services => _scope.ServiceProvider;

    internal EnvironmentRuntime Runtime => Environment.Runtime;
    internal MetadataModel Model => Runtime.Models.Current;
    internal TableService Tables => Services.GetRequiredService<TableService>();

    /// <summary>The <typeparamref name="TEntity"/> table in the installed model.</summary>
    public TableMetadata Table<TEntity>() where TEntity : TableEntity
        => Model.FindTable(typeof(TEntity)) ?? throw new DotFoundryTestException(DotFoundryTestErrors.PageUnknown, $"'{typeof(TEntity).Name}' is not a table of the installed extensions.");

    // ---- Data ----

    /// <summary>
    /// Runs code with <see cref="IDataContext"/> in a unit of work, like an action or a job: triggers, events and
    /// extension services included. It commits at the end; on an exception it rolls back and the exception propagates.
    /// </summary>
    public async Task<TResult> RunAsync<TResult>(Func<IDataContext, Task<TResult>> work, CancellationToken cancellationToken = default)
    {
        using var me = FilterExpression.ForUser(User.UserCode);
        await using var scope = await UnitOfWorkScope.BeginAsync(Services.GetRequiredService<IDbContextFactory<PlatformDbContext>>(), cancellationToken);
        await using var execution = ExtensionExecution.Begin(scope.Context, Services, Runtime.Services);
        var result = await work(scope.Context.Data);
        await scope.CompleteAsync(cancellationToken);
        return result;
    }

    public Task RunAsync(Func<IDataContext, Task> work, CancellationToken cancellationToken = default)
        => RunAsync<bool>(async data => { await work(data); return true; }, cancellationToken);

    /// <summary>
    /// Inserts a row as the platform does (permissions, numbering, <c>OnInsert</c> and subscribers) and returns it with
    /// the computed values.
    /// </summary>
    public async Task<TEntity> InsertAsync<TEntity>(TEntity entity, CancellationToken cancellationToken = default) where TEntity : TableEntity
    {
        using var me = FilterExpression.ForUser(User.UserCode);
        var saved = await Tables.SaveAsync(Table<TEntity>(), entity, null, cancellationToken);
        return (TEntity)saved.Entity;
    }

    /// <summary>Inserts several rows, one by one.</summary>
    public async Task InsertAsync<TEntity>(IEnumerable<TEntity> entities, CancellationToken cancellationToken = default) where TEntity : TableEntity
    {
        foreach (var entity in entities)
            await InsertAsync(entity, cancellationToken);
    }

    /// <summary>
    /// The rows that match the condition, read without tracking (with the session's read permissions).
    /// </summary>
    public Task<List<TEntity>> ListAsync<TEntity>(Expression<Func<TEntity, bool>>? where = null, CancellationToken cancellationToken = default) where TEntity : TableEntity
    {
        Permissions.Require(typeof(TEntity), TablePermission.Read);
        return RunAsync(data => (where is null ? data.Query<TEntity>() : data.Query<TEntity>().Where(where)).AsNoTracking().ToListAsync(cancellationToken), cancellationToken);
    }

    /// <summary>The single row that matches the condition, or null.</summary>
    public async Task<TEntity?> FindAsync<TEntity>(Expression<Func<TEntity, bool>> where, CancellationToken cancellationToken = default) where TEntity : TableEntity
        => (await ListAsync(where, cancellationToken)).SingleOrDefault();

    /// <summary>
    /// The row as the card reads it (with its FlowFields), by its <see cref="TableEntity.SystemId"/>.
    /// </summary>
    public async Task<TEntity> GetAsync<TEntity>(Guid systemId, CancellationToken cancellationToken = default) where TEntity : TableEntity
        => (TEntity)((await Tables.FindAsync(Table<TEntity>(), systemId, cancellationToken))?.Entity
            ?? throw new DotFoundryTestException(DotFoundryTestErrors.RecordNotFound, $"No {typeof(TEntity).Name} with SystemId {systemId}."));

    // ---- Events and jobs ----

    /// <summary>
    /// Publishes an integration event to its subscribers, in a unit of work, like <c>IEventPublisher</c>.
    /// </summary>
    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken = default) where TEvent : IIntegrationEvent
        => RunAsync(_ => Services.GetRequiredService<EventDispatcher>().PublishAsync(integrationEvent, cancellationToken), cancellationToken);

    /// <summary>
    /// Runs a job (<c>[Job]</c>) now as the queue would, in the session's company (or none if it is not per company).
    /// </summary>
    public async Task RunJobAsync<TJob>(IReadOnlyDictionary<string, string>? parameters = null, CancellationToken cancellationToken = default) where TJob : IJob
    {
        var job = Model.Jobs.FirstOrDefault(j => j.ClrType == typeof(TJob))
            ?? throw new DotFoundryTestException(DotFoundryTestErrors.ExtensionInvalid, $"'{typeof(TJob).Name}' is not a [Job] of the installed extensions.");
        await Services.GetRequiredService<ExtensionJobRunner>().RunAsync(Runtime.Name, job.Id, job.PerCompany ? Company : null,
            parameters is null ? null : new Dictionary<string, string>(parameters), cancellationToken);
    }

    // ---- User dialogs ----

    private TestDialogs? _dialogs;

    /// <summary>
    /// Answers to the code's questions, in order: <c>true</c>/<c>false</c> for <c>ConfirmAsync</c>; for a menu, the
    /// position, the option text, an enum value or null (cancel); for <c>LookupAsync</c>/<c>LookupManyAsync</c>, the
    /// row the user picks, a <c>List</c> of rows (an array would count as one answer per row) or null (cancel); for
    /// <c>RunModalAsync</c>, <c>true</c> (OK) or <c>false</c>
    /// (cancel). With answers, the session has a user in front of it (<c>GuiAllowed</c>); without them, asking throws
    /// <c>DF0204</c> as in the API.
    /// </summary>
    public TestDialogs Answer(params object?[] answers)
    {
        if (_dialogs is null)
        {
            _dialogs = new TestDialogs();
            Services.GetRequiredService<DotFoundry.Runtime.Dialogs.DialogPresenter>().Attach(_dialogs);
        }
        _dialogs.Enqueue(answers);
        return _dialogs;
    }

    /// <summary>The questions the code asked (empty if the test gave no answers).</summary>
    public IReadOnlyList<string> Asked => _dialogs?.Asked ?? [];

    /// <summary>
    /// The progress windows the code opened (<c>OpenProgress</c>), with their title, total and last step and text. Only
    /// while the session has a user in front of it (<see cref="Answer"/> was called, even with no answers): without one,
    /// a progress window is not shown, as in a job.
    /// </summary>
    public IReadOnlyList<DotFoundry.Dialogs.IProgressDialog> Progress => _dialogs?.Progress ?? [];

    // ---- Notifications ----

    /// <summary>
    /// The page notices the code sent (<c>context.Notify</c>, <c>Dialog.Notify</c>) as the page would show them: a notice
    /// with the same id replaces the earlier one and <c>Recall</c> removes it. Unlike questions, they need no answers.
    /// </summary>
    public IReadOnlyList<DotFoundry.Notifications.PageNotification> Notifications => _notifications;

    /// <summary>Forgets the page notices sent so far, as when the user closes them.</summary>
    public void ClearNotifications() => _notifications.Clear();

    /// <summary>
    /// Presses the button <paramref name="caption"/> of a page notice that runs a handler
    /// (<c>NotificationAction.Run</c>): in its own transaction, with the session's permissions. Buttons that only open a
    /// record or a page throw <c>DF0306</c>: check their target on <see cref="Notifications"/> instead.
    /// </summary>
    public async Task RunNotificationActionAsync(DotFoundry.Notifications.PageNotification notification, string caption, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        var action = notification.Actions.FirstOrDefault(a => a.Caption == caption)
            ?? throw new DotFoundryTestException(DotFoundryTestErrors.ActionUnavailable, $"The notice '{notification.Message}' has no button '{caption}': it has {string.Join(", ", notification.Actions.Select(a => $"'{a.Caption}'"))}.");
        if (action is not DotFoundry.Notifications.RunNotificationAction run)
            throw new DotFoundryTestException(DotFoundryTestErrors.ActionUnavailable, $"'{caption}' opens a record or a page; only buttons that run a handler can be pressed in a test.");
        await Services.GetRequiredService<DotFoundry.Runtime.Notifications.NotificationActionRunner>().RunAsync(notification, run, cancellationToken);
    }

    /// <summary>
    /// The inbox of the user with code <paramref name="userCode"/> (<c>INotifications.SendAsync</c>), newest first: what
    /// was committed for them, read or not.
    /// </summary>
    public async Task<IReadOnlyList<TestInboxMessage>> InboxAsync(string userCode, CancellationToken cancellationToken = default)
    {
        var rows = await Services.GetRequiredService<DotFoundry.Runtime.Notifications.NotificationInbox>().LatestAsync(userCode, int.MaxValue, cancellationToken);
        return [.. rows.Select(r => new TestInboxMessage(r.EntryNo, r.Message, r.Detail, r.Company, r.SourceRecord, r.Page, r.SentBy, r.ReadAt is not null))];
    }

    // ---- Pages ----

    /// <summary>The page's IOnOpenPage, as when opening it in the UI; returns the filters it requested.</summary>
    private Task<IReadOnlyList<PageFilter>> OpenPageAsync(PageMetadata page, CancellationToken cancellationToken)
        => Services.GetRequiredService<DotFoundry.Runtime.Pages.PageTriggerRunner>().OpenAsync(page, cancellationToken);

    /// <summary>Opens a row's card, as when clicking it in its list.</summary>
    public Task<TestPage<TPage>> OpenCardAsync<TPage>(TableEntity record, CancellationToken cancellationToken = default) where TPage : PageDefinition
        => OpenCardAsync<TPage>(record.SystemId, cancellationToken);

    public async Task<TestPage<TPage>> OpenCardAsync<TPage>(Guid systemId, CancellationToken cancellationToken = default) where TPage : PageDefinition
    {
        var page = PageOf<TPage>(card: true);
        var test = new TestPage<TPage>(this, page);
        await OpenPageAsync(page, cancellationToken);
        await test.LoadCardAsync(systemId, cancellationToken);
        return test;
    }

    /// <summary>
    /// Opens a new card ("New"), with the C# default values and, if given, those in <paramref name="defaults"/> (as when
    /// opening it from a subpage: the link field already filled in). A setup page opens with its row.
    /// </summary>
    public async Task<TestPage<TPage>> OpenNewAsync<TPage>(IReadOnlyDictionary<string, object?>? defaults = null, CancellationToken cancellationToken = default) where TPage : PageDefinition
    {
        var page = PageOf<TPage>(card: true);
        var test = new TestPage<TPage>(this, page);
        await OpenPageAsync(page, cancellationToken);
        await test.NewCardAsync(defaults?.Select(d => new ListFilter(d.Key, ListOperator.Equals, d.Value)).ToList(), cancellationToken);
        return test;
    }

    /// <summary>
    /// Opens a list with filters like those in its URL: <c>"Blocked=Yes"</c>, <c>"Balance=&gt;1000"</c> (filter
    /// syntax). Its <c>SourceTableView</c> and sort order are applied too.
    /// </summary>
    public async Task<TestPage<TPage>> OpenListAsync<TPage>(params string[] filters) where TPage : PageDefinition
    {
        var page = PageOf<TPage>(card: false);
        var test = new TestPage<TPage>(this, page);
        // IOnOpenPage filters: hidden ones stay fixed; visible ones apply unless the test gives its own.
        var opened = await OpenPageAsync(page, CancellationToken.None);
        test.SetFixed([.. opened.Where(f => f.Hidden).Select(f => ListFilter.Of(page.Table.FindField(f.Field)?.Key ?? f.Field, f.Filter))]);
        test.SetFilters(filters.Length > 0
            ? [.. filters.Select(f => ParseFilter(page.Table, f))]
            : [.. opened.Where(f => !f.Hidden).Select(f => ListFilter.Of(page.Table.FindField(f.Field)?.Key ?? f.Field, f.Filter))]);
        await test.RefreshAsync();
        return test;
    }

    internal PageMetadata PageOf<TPage>(bool card) where TPage : PageDefinition => PageOf(typeof(TPage), card);

    internal PageMetadata PageOf(Type pageType, bool card)
    {
        var page = Model.FindPage(pageType.FullName!)
            ?? throw new DotFoundryTestException(DotFoundryTestErrors.PageUnknown, $"'{pageType.Name}' is not a page of the installed extensions (add its extension to the environment).");
        var isCard = page.Kind == PageKind.Card;
        var isList = page.Kind is PageKind.List or PageKind.ListPart;
        if (card ? !isCard : !isList)
            throw new DotFoundryTestException(DotFoundryTestErrors.PageUnknown, $"'{pageType.Name}' is a {page.Kind} page: open it with {(isCard ? "OpenCardAsync/OpenNewAsync" : "OpenListAsync")}.");
        if (!Permissions.CanRun(page.ClrType))
            throw new DotFoundryTestException(DotFoundryTestErrors.ActionDenied, $"User {User.UserCode} cannot open page '{page.Caption}'.");
        return page;
    }

    /// <summary>
    /// <c>Field=filter</c>: the field by name (or <c>Extension.Field</c>) and the filter in filter syntax.
    /// </summary>
    internal static ListFilter ParseFilter(TableMetadata table, string text)
    {
        var equals = text.IndexOf('=');
        if (equals <= 0)
            throw new ArgumentException($"'{text}' is not a filter: write Field=filter, for example Blocked=Yes.", nameof(text));
        var name = text[..equals].Trim();
        var field = table.FindField(name) ?? table.AllFields.FirstOrDefault(f => f.Property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new DotFoundryTestException(DotFoundryTestErrors.FieldNotOnPage, $"Table '{table.Caption}' has no field '{name}'.");
        return ListFilter.Of(field.Key, text[(equals + 1)..]);
    }

    public ValueTask DisposeAsync() => _scope.DisposeAsync();
}

/// <summary>
/// A message in a user's inbox, as <see cref="TestSession.InboxAsync"/> reads it: its text, the company it was sent from,
/// the record and page it opens, who sent it and whether it was read.
/// </summary>
public sealed record TestInboxMessage(int EntryNo, string Message, string? Detail, string? Company, Guid? Record, string? Page, string? SentBy, bool Read);
