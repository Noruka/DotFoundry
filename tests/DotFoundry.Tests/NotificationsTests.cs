using Microsoft.Extensions.DependencyInjection;
using Northwind.Helpdesk;
using Northwind.Projects;
using DotFoundry.Data.Querying;
using DotFoundry.Dialogs;
using DotFoundry.Notifications;
using DotFoundry.Runtime.Notifications;
using DotFoundry.Security;
using DotFoundry.Tables;
using DotFoundry.Testing;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>A user directory for the tests: ADMIN, EVA and MARC exist, anyone else does not.</summary>
internal sealed class NoticeUsers : IUserDirectory
{
    private static readonly PlatformUser[] Users = [new("ADMIN", "Administrator", null), new("EVA", "Eva Ruiz", null), new("MARC", "Marc Vidal", null)];

    public Task<IReadOnlyList<PlatformUser>> SearchAsync(string? text, int skip, int take, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<PlatformUser>>([.. Users.Skip(skip).Take(take)]);

    public Task<PlatformUser?> FindAsync(string code, CancellationToken cancellationToken = default)
        => Task.FromResult(Users.FirstOrDefault(u => u.Code.Equals(code, StringComparison.OrdinalIgnoreCase)));
}

/// <summary>An extension compiled in the test that sends page notices and user notifications, and their errors.</summary>
public sealed class NoticesTestEnvironment : DotFoundryTestEnvironment
{
    public const string Source = """
        [Table("note")] public class Note : TableEntity
        {
            [Key, MaxLength(20)] public string No { get; set; } = "";
            [MaxLength(60)] public string Title { get; set; } = "";
            public int Count { get; set; }
        }

        public class Bump : DotFoundry.Notifications.INotificationHandler
        {
            public async System.Threading.Tasks.Task RunAsync(DotFoundry.Notifications.NotificationHandlerContext context)
            {
                var note = await context.RecordAsync<Note>();
                note!.Count += int.Parse(context.Notification.Data["By"]);
            }
        }

        public class Fails : DotFoundry.Notifications.INotificationHandler
        {
            public async System.Threading.Tasks.Task RunAsync(DotFoundry.Notifications.NotificationHandlerContext context)
            {
                (await context.RecordAsync<Note>())!.Count = 99;
                throw new PlatformException("Cannot bump.");
            }
        }

        [Page] public class NoteCard : CardPage<Note>
        {
            protected override void Build(CardBuilder<Note> card) => card.Group("General", g => { g.Field(n => n.No); g.Field(n => n.Title); g.Field(n => n.Count); });

            [PageAction("Notify")]
            public void NotifyAll(Note note, ActionContext<Note> context)
            {
                context.Notify(new DotFoundry.Notifications.PageNotification("First") { Id = "kit.notices:same" });
                context.Notify(new DotFoundry.Notifications.PageNotification("Second") { Id = "kit.notices:same", Record = note }
                    .WithData("By", "2")
                    .WithAction(DotFoundry.Notifications.NotificationAction.Run<Bump>("Bump"))
                    .WithAction(DotFoundry.Notifications.NotificationAction.Run<Fails>("Fail"))
                    .WithAction(DotFoundry.Notifications.NotificationAction.ShowRecord()));
                context.Notify(new DotFoundry.Notifications.PageNotification("Without id"));
                context.Recall("kit.notices:other");
            }

            [PageAction("Recall")]
            public void RecallSame(ActionContext<Note> context) => context.Recall("kit.notices:same");

            [PageAction("Notify and fail")]
            public void NotifyAndFail(ActionContext<Note> context)
            {
                context.Notify(new DotFoundry.Notifications.PageNotification("Before the error"));
                throw new PlatformException("Failed after notifying.");
            }

            [PageAction("Send")]
            public async System.Threading.Tasks.Task Send(Note note, ActionContext<Note> context, DotFoundry.Notifications.INotifications notifications)
                => context.Message((await notifications.SendAsync("eva", new DotFoundry.Notifications.UserNotification("Look at " + note.No) { Record = note, Detail = "Please" })).ToString());

            [PageAction("Send list")]
            public System.Threading.Tasks.Task SendList(DotFoundry.Notifications.INotifications notifications)
                => notifications.SendAsync("EVA", new DotFoundry.Notifications.UserNotification("Notes to check")
                {
                    Page = typeof(NoteList),
                    Filters = new System.Collections.Generic.Dictionary<string, string> { ["Title"] = "A*" },
                });

            [PageAction("Send and fail")]
            public async System.Threading.Tasks.Task SendAndFail(Note note, DotFoundry.Notifications.INotifications notifications)
            {
                await notifications.SendAsync("EVA", "Never delivered", note);
                throw new PlatformException("Failed after sending.");
            }

            [PageAction("Send to nobody")]
            public System.Threading.Tasks.Task SendToNobody(DotFoundry.Notifications.INotifications notifications) => notifications.SendAsync("NOBODY", "Hello");

            [PageAction("Send too long")]
            public System.Threading.Tasks.Task SendTooLong(DotFoundry.Notifications.INotifications notifications) => notifications.SendAsync("EVA", new string('x', 501));

            [PageAction("Send a card without record")]
            public System.Threading.Tasks.Task SendCard(DotFoundry.Notifications.INotifications notifications)
                => notifications.SendAsync("EVA", new DotFoundry.Notifications.UserNotification("A card") { Page = typeof(NoteCard) });

            [PageAction("Send a page that is not one")]
            public System.Threading.Tasks.Task SendNotAPage(DotFoundry.Notifications.INotifications notifications)
                => notifications.SendAsync("EVA", new DotFoundry.Notifications.UserNotification("Nowhere") { Page = typeof(string) });
        }

        [Page] public class NoteList : ListPage<Note>
        {
            protected override void Build(ListBuilder<Note> list) { list.Column(n => n.No); list.Column(n => n.Title); }
        }
        """;

    public static readonly System.Reflection.Assembly Assembly = DynamicAssembly.Compile("kit.notices", Source, "Kit.Notices");

    protected override void Configure(DotFoundryTestOptions options)
        => options.AddExtension(Assembly).ConfigurePlatform(services => services.AddSingleton<IUserDirectory, NoticeUsers>());
}

/// <summary>The samples that use notifications: Projects (a notice from a field validation) and Helpdesk (inbox messages).</summary>
public sealed class NotificationSamplesEnvironment : DotFoundryTestEnvironment
{
    protected override void Configure(DotFoundryTestOptions options)
        => options.AddExtension<Project>().AddExtension<Northwind.Crm.Account>().AddExtension<Ticket>()
            .ConfigurePlatform(services => services.AddSingleton<IUserDirectory, NoticeUsers>());
}

/// <summary>
/// Page notices (shown at once, replaced by id, recalled, kept when the work fails, their buttons in their own
/// transaction) and user notifications (in the sender's transaction, delivered on commit, their errors <c>DF0571</c>–<c>DF0573</c>,
/// the inbox and its retention).
/// </summary>
public class NotificationsTests(NoticesTestEnvironment env, NotificationSamplesEnvironment samples)
    : IClassFixture<NoticesTestEnvironment>, IClassFixture<NotificationSamplesEnvironment>
{
    [Fact]
    public void Without_a_user_in_front_a_notice_is_dropped_and_asks_nothing()
    {
        Dialog.Notify(new PageNotification("Nobody sees this") { Id = "kit:dropped" });
        Dialog.Recall("kit:dropped");
        Assert.False(Dialog.GuiAllowed);
        Assert.Throws<ArgumentException>(() => new PageNotification("Bad id") { Id = new string('x', PageNotification.MaxIdLength + 1) });
    }

    [Fact]
    public async Task A_notice_with_the_same_id_replaces_the_one_shown_and_recall_removes_it()
    {
        env.SkipIfUnavailable();
        await using var session = env.Admin;
        var card = await OpenNoteAsync(session, "N-1");

        await Invoke(card, "NotifyAll");
        Assert.Equal(["Second", "Without id"], session.Notifications.Select(n => n.Message));
        var second = session.Notifications[0];
        Assert.Equal(["Bump", "Fail", "Show record"], second.Actions.Select(a => a.Caption));
        Assert.Equal("2", second.Data["By"]);

        await Invoke(card, "RecallSame");
        Assert.Equal(["Without id"], session.Notifications.Select(n => n.Message));
    }

    [Fact]
    public async Task A_notice_stays_when_the_work_then_fails()
    {
        env.SkipIfUnavailable();
        await using var session = env.Admin;
        var card = await OpenNoteAsync(session, "N-2");
        await Assert.ThrowsAnyAsync<Exception>(() => Invoke(card, "NotifyAndFail"));
        Assert.Equal("Before the error", Assert.Single(session.Notifications).Message);
    }

    [Fact]
    public async Task A_notice_button_runs_its_handler_in_its_own_transaction()
    {
        env.SkipIfUnavailable();
        await using var session = env.Admin;
        var card = await OpenNoteAsync(session, "N-3");
        await Invoke(card, "NotifyAll");
        var notice = session.Notifications[0];

        await session.RunNotificationActionAsync(notice, "Bump");
        Assert.Equal(2, CountOf(await FindNoteAsync(session, "N-3")));

        // A handler that fails saves nothing and says why.
        var failed = await Assert.ThrowsAsync<PlatformException>(() => session.RunNotificationActionAsync(notice, "Fail"));
        Assert.Equal("Cannot bump.", failed.Message);
        Assert.Equal(2, CountOf(await FindNoteAsync(session, "N-3")));

        // Opening the record is the UI's job: the kit only presses buttons that run code.
        var opens = await Assert.ThrowsAsync<DotFoundryTestException>(() => session.RunNotificationActionAsync(notice, "Show record"));
        Assert.Equal(DotFoundryTestErrors.ActionUnavailable, opens.Code);
        var missing = await Assert.ThrowsAsync<DotFoundryTestException>(() => session.RunNotificationActionAsync(notice, "Nope"));
        Assert.Contains("'Bump', 'Fail', 'Show record'", missing.Message);
    }

    [Fact]
    public async Task A_message_is_written_with_the_work_and_reaches_the_inbox_on_commit()
    {
        env.SkipIfUnavailable();
        await using var session = env.Admin;
        var card = await OpenNoteAsync(session, "N-4");
        var signals = session.Services.GetRequiredService<NotificationSignals>();
        var told = 0;
        using var listening = signals.Listen(NotificationSignals.KeyOf(env.Runtime), "EVA", () => told++);
        var before = (await session.InboxAsync("EVA")).Count;

        var number = int.Parse(Assert.Single((await Invoke(card, "Send")).Messages));
        var inbox = await session.InboxAsync("EVA");
        var message = inbox[0];
        Assert.Equal(before + 1, inbox.Count);
        Assert.Equal((number, "Look at N-4", "Please", session.Company, false), (message.EntryNo, message.Message, message.Detail, message.Company, message.Read));
        Assert.Equal((await FindNoteAsync(session, "N-4")).SystemId, message.Record);
        Assert.Equal("ADMIN", message.SentBy);
        Assert.Equal(1, told);

        // The work fails after sending: the message goes with it and nobody is told.
        await Assert.ThrowsAnyAsync<Exception>(() => Invoke(card, "SendAndFail"));
        Assert.Equal(before + 1, (await session.InboxAsync("EVA")).Count);
        Assert.Equal(1, told);

        // A list with filters, stored as they are given.
        await Invoke(card, "SendList");
        var list = (await session.InboxAsync("EVA"))[0];
        Assert.Equal(("Notes to check", "NoteList", null), (list.Message, list.Page, list.Record));
    }

    [Fact]
    public async Task Reading_marks_the_users_messages_and_tells_their_other_tabs()
    {
        env.SkipIfUnavailable();
        await using var session = env.Admin;
        var card = await OpenNoteAsync(session, "N-5");
        await Invoke(card, "Send");
        await Invoke(card, "Send");
        var inbox = session.Services.GetRequiredService<NotificationInbox>();
        Assert.True(await inbox.UnreadCountAsync("EVA") >= 2);
        Assert.Equal(0, await inbox.UnreadCountAsync("MARC"));

        var latest = await inbox.LatestAsync("EVA", 1);
        await inbox.MarkReadAsync("MARC", latest[0].EntryNo);
        Assert.False((await session.InboxAsync("EVA"))[0].Read);
        await inbox.MarkReadAsync("EVA", latest[0].EntryNo);
        Assert.True((await session.InboxAsync("EVA"))[0].Read);
        await inbox.MarkAllReadAsync("EVA");
        Assert.Equal(0, await inbox.UnreadCountAsync("EVA"));
    }

    [Fact]
    public async Task Sending_checks_the_user_the_text_and_the_page()
    {
        env.SkipIfUnavailable();
        await using var session = env.Admin;
        var card = await OpenNoteAsync(session, "N-6");
        foreach (var (action, code) in new[]
                 {
                     ("SendToNobody", NotificationErrors.UnknownUser), ("SendTooLong", NotificationErrors.TooLong),
                     ("SendCard", NotificationErrors.InvalidPage), ("SendNotAPage", NotificationErrors.InvalidPage),
                 })
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(() => Invoke(card, action));
            Assert.Contains(code, error.Message);
        }
    }

    [Fact]
    public async Task Hidden_notices_are_kept_per_user_and_retention_deletes_old_messages()
    {
        env.SkipIfUnavailable();
        await using var session = env.Admin;
        var inbox = session.Services.GetRequiredService<NotificationInbox>();
        await inbox.HideAsync("EVA", "kit.notices:same", "Second");
        await inbox.HideAsync("EVA", "kit.notices:same", "Second");
        Assert.Contains("kit.notices:same", await inbox.HiddenAsync("EVA"));
        Assert.DoesNotContain("kit.notices:same", await inbox.HiddenAsync("MARC"));

        var card = await OpenNoteAsync(session, "N-7");
        await Invoke(card, "Send");
        var factory = session.Services.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<DotFoundry.Data.PlatformDbContext>>();
        var retention = new NotificationRetention(null!, null!, new DotFoundry.Runtime.PlatformOptions(), new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow.AddDays(91)),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<NotificationRetention>.Instance);
        Assert.Equal(0, await retention.CleanAsync(factory, 0));
        Assert.True(await retention.CleanAsync(factory, 90) >= 1);
        Assert.Empty(await session.InboxAsync("EVA"));
    }

    [Fact]
    public async Task Estimating_tasks_over_the_budget_shows_a_notice_that_can_raise_it()
    {
        samples.SkipIfUnavailable();
        await using var session = samples.Admin;
        await session.InsertAsync(new Project { Code = "NT-BUD", Name = "Budget walk", BudgetHours = 20 });
        await session.InsertAsync(new ProjectTask { ProjectCode = "NT-BUD", Title = "Design", EstimateHours = 10 });
        var build = await session.InsertAsync(new ProjectTask { ProjectCode = "NT-BUD", Title = "Build" });
        var card = await session.OpenCardAsync<TaskCard>(build);

        await card.SetAsync<ProjectTask, decimal>(t => t.EstimateHours, 15);
        var notice = Assert.Single(session.Notifications);
        Assert.Equal(RaiseBudgetToEstimates.NoticeId, notice.Id);
        Assert.Equal("The estimates of Budget walk add up to 25 h, over its budget of 20 h.", notice.Message);
        Assert.Equal(["Open project", "Raise the budget"], notice.Actions.Select(a => a.Caption));

        await card.SetAsync<ProjectTask, decimal>(t => t.EstimateHours, 18);
        Assert.Contains("28 h", Assert.Single(session.Notifications).Message);
        await card.LeaveAsync();

        await session.RunNotificationActionAsync(session.Notifications[0], "Raise the budget");
        Assert.Equal(28, (await session.FindAsync<Project>(p => p.Code == "NT-BUD"))!.BudgetHours);

        // Back under the budget, the notice goes away.
        card = await session.OpenCardAsync<TaskCard>(build);
        await card.SetAsync<ProjectTask, decimal>(t => t.EstimateHours, 5);
        Assert.Empty(session.Notifications);
    }

    [Fact]
    public async Task Assigning_a_ticket_and_breaching_its_sla_tell_the_agent_in_their_inbox()
    {
        samples.SkipIfUnavailable();
        await using var session = samples.Admin;
        var eva = (await session.FindAsync<Agent>(a => a.Code == "EVA"))!;
        await session.RunAsync(async data =>
        {
            data.Query<Agent>().First(a => a.Code == "EVA").UserCode = "EVA";
            await data.SaveChangesAsync();
        });
        var ticket = (await session.FindAsync<Ticket>(t => t.AccountNo == "CT-2000"))!;
        var card = await session.OpenCardAsync<TicketCard>(ticket);

        session.Answer(eva);
        Assert.Equal("Assigned to Eva Ruiz.", Assert.Single((await card.InvokeAsync(nameof(TicketCard.AssignTo))).Messages));
        var assigned = (await session.InboxAsync("EVA"))[0];
        Assert.Equal($"ADMIN assigned ticket #{ticket.No} to you: {ticket.Subject}", assigned.Message);
        Assert.Equal(ticket.SystemId, assigned.Record);

        // Assigning to yourself tells nobody.
        var admin = (await session.FindAsync<Agent>(a => a.Code == "ADMIN"))!;
        session.Answer(admin);
        await card.InvokeAsync(nameof(TicketCard.AssignTo));
        Assert.Empty(await session.InboxAsync("ADMIN"));

        // The SLA monitor, a job, tells the agent of each ticket it flags.
        await session.RunAsync(async data =>
        {
            var row = data.Query<Ticket>().First(t => t.No == ticket.No);
            row.AgentCode = "EVA";
            row.DueAt = DateTimeOffset.UtcNow.AddHours(-1);
            await data.SaveChangesAsync();
        });
        await session.RunJobAsync<SlaMonitorJob>();
        Assert.Equal($"Ticket #{ticket.No} is past its SLA: {ticket.Subject}", (await session.InboxAsync("EVA"))[0].Message);
    }

    private static async Task<dynamic> OpenNoteAsync(TestSession session, string no)
    {
        var note = (TableEntity)Activator.CreateInstance(NoticesTestEnvironment.Assembly.GetType("Note")!)!;
        note.GetType().GetProperty("No")!.SetValue(note, no);
        note.GetType().GetProperty("Title")!.SetValue(note, "Note " + no);
        var table = session.Environment.Model.FindTable(note.GetType())!;
        var saved = (TableEntity)(await session.Services.GetRequiredService<DotFoundry.Runtime.TableService>().SaveAsync(table, note, null)).Entity;
        var method = typeof(TestSession).GetMethods().Single(m => m.Name == nameof(TestSession.OpenCardAsync) && m.IsGenericMethodDefinition
            && m.GetParameters() is [{ ParameterType: var first }, _] && first == typeof(Guid));
        var task = (Task)method.MakeGenericMethod(NoticesTestEnvironment.Assembly.GetType("NoteCard")!).Invoke(session, [saved.SystemId, CancellationToken.None])!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    private static async Task<TableEntity> FindNoteAsync(TestSession session, string no)
    {
        var table = session.Environment.Model.FindTable(NoticesTestEnvironment.Assembly.GetType("Note")!)!;
        var page = await session.Services.GetRequiredService<DotFoundry.Runtime.TableService>().ListAsync(table,
            new ListQuery { Filters = [new ListFilter("No", ListOperator.Equals, no)], Take = 1 }, count: false);
        return Assert.Single(page.Items);
    }

    private static int CountOf(TableEntity note) => (int)note.GetType().GetProperty("Count")!.GetValue(note)!;

    private static Task<TestActionResult> Invoke(dynamic card, string action) => (Task<TestActionResult>)card.InvokeAsync(action, null, null, CancellationToken.None);
}
