# Notifications

**English** · [Español](../es/sdk/notifications.md)

There are two ways to tell users something without stopping them:

- a **page notice**: a bar at the top of the page the user is working on, shown at once, with buttons that open a record
  or a page or run extension code. It is for the user in front of the screen, about what they are doing now;
- a **user notification**: a message stored in a user's inbox, sent from any code (an action, a subscriber, a job) to
  any user. The bell in the app bar shows how many unread messages the user has, in real time.

Neither blocks the code nor asks anything: for a question, use the dialogs of
[Dialogs and page triggers](../dialogs-triggers.md).

## Page notices (`Notify`)

```csharp
public class TaskEvents
{
    [EventSubscriber<ProjectTask>(TableEvent.OnAfterValidate, Field = nameof(ProjectTask.EstimateHours))]
    public void WarnOverBudget(ProjectTask task, IDataContext data)
    {
        var project = data.Query<Project>().First(p => p.Code == task.ProjectCode);
        var estimates = data.Query<ProjectTask>().Where(t => t.ProjectCode == task.ProjectCode && t.No != task.No).Sum(t => t.EstimateHours)
            + task.EstimateHours;
        if (estimates <= project.BudgetHours)
        {
            Dialog.Recall(RaiseBudgetToEstimates.NoticeId);
            return;
        }
        Dialog.Notify(new PageNotification(T("The estimates of {0} add up to {1:N0} h, over its budget of {2:N0} h.", project.Name, estimates, project.BudgetHours))
            {
                Id = RaiseBudgetToEstimates.NoticeId,
                Record = project,
            }
            .WithAction(NotificationAction.ShowRecord(T("Open project")))
            .WithAction(NotificationAction.Run<RaiseBudgetToEstimates>(T("Raise the budget"))));
    }
}
```

- **Where.** `context.Notify(notice)` in an action (`ActionContext`) and in a page trigger (`PageContext`), and
  `Dialog.Notify(notice)` from any code that runs for a user: a field validation, a table or action subscriber, a
  service they call. Without a user in front (an API request, a job) the notice is dropped, and nothing fails.
- **What the user sees.** A bar above the page with the message, the `Detail` under it and the buttons in order; it stays
  in view under the app bar while the page scrolls. It does not stop the user, who can close it. It stays while the user
  is on the page and goes away when they open another one.
- **Shown at once.** A notice is not part of the transaction: if the work fails afterwards, the notice stays next to the
  error. Send it once you know it applies.
- **Ids.** `Id` names the kind of notice, unique in the environment: prefix it with the extension id
  (`northwind.projects:estimates-over-budget`). A notice with the same id replaces the one shown (the message
  updates as the user types), `Recall(id)` removes it, and the user can choose **Don't show again**. Without an id each
  notice is shown and can only be closed. An id has at most 100 characters.
- **Don't show again.** The user's choice is kept per user and per id: that kind of notice is no longer shown to them
  in any company. They see the list and can undo it in **My settings**, "Hidden notifications".
- **Buttons.** `NotificationAction.ShowRecord(caption)` opens the notice's `Record` on its table's card,
  `NotificationAction.OpenPage<TPage>(caption, filters)` opens a list with filters or a card for the record, and
  `NotificationAction.Run<THandler>(caption)` runs extension code (below). `WithData(key, value)` stores plain text for
  the handler; it is never shown.

### Buttons that run code (`INotificationHandler`)

A handler is a class that implements `INotificationHandler`. It runs when the user presses its button, after the card
has written what the user typed: in its own transaction, with the user's permissions plus the indirect permissions the class declares, created through dependency
injection like a service.

```csharp
public class RaiseBudgetToEstimates : INotificationHandler
{
    public const string NoticeId = "northwind.projects:estimates-over-budget";

    public async Task RunAsync(NotificationHandlerContext context)
    {
        if (await context.RecordAsync<Project>() is not { } project)
            return;
        project.BudgetHours = context.Data.Query<ProjectTask>().Where(t => t.ProjectCode == project.Code).Sum(t => t.EstimateHours);
    }
}
```

- `context.RecordAsync<T>()` reads the notice's record again, tracked in the handler's transaction (null if it has none
  or it no longer exists); `context.Data` is the handler's `IDataContext`; `context.Notification.Data` holds what the
  notice put there with `WithData`.
- If the handler throws, nothing it did is saved and its error appears on the notice. If it works, the notice goes away,
  a message says it is done and the page is reloaded.
- A handler whose extension is no longer installed does not run (`DF0570`).
- Handlers go in `NotificationHandlers/` with the `.NotificationHandler.cs` suffix
  ([Project structure](create-extension.md#project-structure)).

## User notifications (`INotifications`)

`INotifications` is injected into actions, page triggers, subscribers, services and jobs. `SendAsync` writes a message to
a user's inbox and returns its number:

```csharp
[PageAction("Assign to…", Icon = Icon.UserPlus, Permission = "Modify")]
public async Task AssignTo(Ticket ticket, ActionContext<Ticket> context, INotifications notifications)
{
    var agent = await context.LookupAsync<AgentList, Agent>(new Dictionary<string, string> { [nameof(Agent.Active)] = "Yes" });
    if (agent is null) return;
    ticket.AgentCode = agent.Code;
    if (agent.UserCode is { } user && user != context.User.UserCode)
        await notifications.SendAsync(user, T("{0} assigned ticket #{1} to you: {2}", context.User.DisplayName, ticket.No, ticket.Subject), ticket, context.CancellationToken);
    context.Message(T("Assigned to {0}.", agent.Name));
}
```

- **Recipient.** The code of a platform user, as a `[UserCode]` field holds it. A user that does not exist fails with
  `DF0571`.
- **In the caller's transaction.** The message is a row written with the rest of the work: if the work fails and rolls
  back, it is not delivered. When the transaction commits, the bell of every tab the user has open in the environment
  updates at once; a message committed by another server process (a separate job server, another replica) shows within
  a minute.
- **What opening it shows.** `SendAsync(user, message, record)` opens the record on its card. With a `UserNotification`,
  `Page` chooses the page: a list with `Filters` (field → filter, as in its address), or a card for `Record`. A page that
  is not installed, a card without a saved record or a filter on a field the page's table does not have fail with
  `DF0573`.
- **Texts.** `Message` has at most 500 characters and `Detail` at most 2,000 (`DF0572`). They are stored as given:
  translate them into the recipient's language if it can differ from the sender's.
- **Per environment.** The inbox belongs to the environment, not to the company: each message records the company it
  was sent from and opens in that company, switching to it if needed.
- **Sender.** The message keeps who sent it: the acting user's code, the name of an API client, or nobody for a job
  that runs as the system.
- **Retention.** A daily job (`dotfoundry:notification-retention`, 2:00 UTC) deletes messages older than
  `DotFoundry:Notifications:RetentionDays` days (90 by default, 0 keeps them all; [Deployment](../deployment.md)).

### The inbox

The bell in the app bar shows the number of unread messages. It opens a panel on the right with the latest 50, newest
first: each one with its message, its detail, when it was sent, by whom and from which company. **Open** marks it as read
and opens its record or page; the check marks it as read without opening it, and **Mark all as read** marks them all.

## Testing

The test kit collects the notices shown in a session and reads inboxes
([Extension testing](../extension-testing.md#notifications)):

```csharp
await card.SetAsync<ProjectTask, decimal>(t => t.EstimateHours, 15);
var notice = Assert.Single(session.Notifications);
await session.RunNotificationActionAsync(notice, "Raise the budget");

var inbox = await session.InboxAsync("EVA");
Assert.Equal("Ticket #12 is past its SLA: Printer down", inbox[0].Message);
```
