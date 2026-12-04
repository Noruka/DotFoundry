using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using MailKit.Net.Smtp;
using MimeKit;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.Email;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Outgoing email: addresses, HTML sanitization, retry delays and failure classification; <c>[EmailAccountCode]</c> in
/// the metadata; enqueueing in an action's transaction (and leaving nothing on rollback); sending over SMTP against an
/// in-process server with attachments, retries, permanent failures, events and two concurrent sends; Microsoft Graph
/// with a fake HTTP handler (small message, and a large attachment through an upload session) and cleanup.
/// </summary>
public class EmailTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly Assembly Package = DynamicAssembly.Compile("t.mail", """
        namespace TMail;
        using System.Linq;
        using System.Threading;
        using System.Threading.Tasks;
        using DotFoundry.Email;
        using DotFoundry.Events;

        [Table("mail_setup"), Caption("Mail Setup")]
        public class MailSetup : SetupTable
        {
            [MaxLength(20), EmailAccountCode, Field("notification_account"), Caption("Notification Email Account")]
            public string? NotificationAccount { get; set; }
        }

        [Table("ticket"), Caption("Ticket")]
        public class Ticket : TableEntity
        {
            [Key, MaxLength(10), Field("no")] public string No { get; set; } = "";
            [MaxLength(250), Field("email")] public string Email { get; set; } = "";
            [MaxLength(100), Field("notified")] public string? Notified { get; set; }
        }

        [Page, Caption("Ticket")]
        public class TicketCard : CardPage<Ticket>
        {
            protected override void Build(CardBuilder<Ticket> card) => card.Group("General", g => g.Field(t => t.No));

            [PageAction("Notify")]
            public async Task Notify(Ticket ticket, IDataContext data, IEmail email, CancellationToken cancellationToken)
            {
                var setup = await data.SetupAsync<MailSetup>();
                await email.EnqueueAsync(new EmailMessage
                {
                    To = [ticket.Email],
                    Cc = ["Boss <boss@example.com>"],
                    Subject = "Ticket " + ticket.No,
                    Body = "<p onclick=\"x()\">Hello <b>there</b><script>alert(1)</script><img src=\"cid:logo\"></p>",
                    IsHtml = true,
                    Attachments = [EmailAttachment.FromBytes(System.Text.Encoding.UTF8.GetBytes("report"), "report.txt", "text/plain"),
                                   EmailAttachment.FromBytes(new byte[] { 1, 2, 3 }, "logo.png", "image/png", contentId: "logo")],
                    Source = ticket,
                }, setup.NotificationAccount, cancellationToken);
            }

            [PageAction("Notify then fail")]
            public async Task NotifyThenFail(Ticket ticket, IEmail email, CancellationToken cancellationToken)
            {
                await email.EnqueueAsync(new EmailMessage { To = [ticket.Email], Subject = "Never", Body = "x" }, null, cancellationToken);
                throw new PlatformException("Rolled back.");
            }

            [PageAction("Notify badly")]
            public Task NotifyBadly(Ticket ticket, IEmail email, CancellationToken cancellationToken)
                => email.EnqueueAsync(new EmailMessage { To = ["not an address"], Subject = "Bad", Body = "x" }, null, cancellationToken);

            [PageAction("Notify with")]
            public Task NotifyWith(Ticket ticket, IEmail email, CancellationToken cancellationToken)
                => email.EnqueueAsync(new EmailMessage { To = [ticket.Email], Subject = "Via " + ticket.No, Body = "plain" }, ticket.Notified, cancellationToken);
        }

        public class MailSubscribers
        {
            [EventSubscriber]
            public void Sent(OnAfterEmailSent e, IDataContext data)
            {
                var ticket = data.Query<Ticket>().FirstOrDefault(t => t.SystemId == e.SourceRecord);
                if (ticket is not null) ticket.Notified = "Sent " + e.EntryNo;
            }

            [EventSubscriber]
            public void Failed(OnAfterEmailFailed e, IDataContext data)
            {
                var ticket = data.Query<Ticket>().FirstOrDefault(t => t.SystemId == e.SourceRecord);
                if (ticket is not null) ticket.Notified = "Failed";
            }
        }
        """, "TMail");

    // --- Unidades -------------------------------------------------------------------------------------------------------

    [Fact]
    public void Addresses_are_parsed_deduplicated_and_rejected_when_malformed()
    {
        var parsed = EmailAddresses.Parse(["ana@example.com; Bea <bea@example.com>", "ANA@example.com", null]);
        Assert.Equal(["ana@example.com", "bea@example.com"], parsed.Select(a => a.Address));
        Assert.Equal("Bea", parsed[1].Name);
        foreach (var bad in new[] { "no-at", "a@b", "a@@b.com", "a b@c.com", "@x.com", "a@.com" })
        {
            var ex = Assert.Throws<EmailException>(() => EmailAddresses.Parse([bad]));
            Assert.Equal(EmailErrors.InvalidAddress, ex.Code);
        }
    }

    [Fact]
    public void Html_is_sanitized_but_keeps_formatting_and_inline_images()
    {
        var html = EmailHtml.Sanitize("<p onclick=\"steal()\" class=\"x\">Hi <b>there</b><script>alert(1)</script><img src=\"cid:logo\"><a href=\"javascript:x()\">l</a><form><input></form></p>");
        Assert.DoesNotContain("script", html);
        Assert.DoesNotContain("onclick", html);
        Assert.DoesNotContain("javascript", html);
        Assert.DoesNotContain("<form", html);
        Assert.DoesNotContain("<input", html);
        Assert.Contains("<b>there</b>", html);
        Assert.Contains("cid:logo", html);
        Assert.Contains("class=\"x\"", html);
    }

    [Fact]
    public void Retries_wait_longer_each_time_and_fail_after_the_last_attempt()
    {
        Assert.Equal([1, 5, 15, 60, 240, 240], Enumerable.Range(1, 6).Select(n => EmailRetries.Delay(n).TotalMinutes));
        var now = DateTimeOffset.UtcNow;
        var entry = new EmailOutboxEntry { Status = EmailStatus.Sending, SendingSince = now };
        EmailDispatcher.Apply(entry, (null, "busy", true), maxAttempts: 2, now);
        Assert.Equal((EmailStatus.Queued, 1, now.AddMinutes(1)), (entry.Status, entry.Attempts, entry.NextAttemptAt));
        Assert.Null(entry.SendingSince);
        EmailDispatcher.Apply(entry, (null, "busy", true), maxAttempts: 2, now);
        Assert.Equal((EmailStatus.Failed, 2), (entry.Status, entry.Attempts));
        var permanent = new EmailOutboxEntry();
        EmailDispatcher.Apply(permanent, (null, "rejected", false), maxAttempts: 6, now);
        Assert.Equal(EmailStatus.Failed, permanent.Status);
        var sent = new EmailOutboxEntry { LastError = "old" };
        EmailDispatcher.Apply(sent, ("<id@x>", null, false), maxAttempts: 6, now);
        Assert.Equal((EmailStatus.Sent, "<id@x>", null, now), (sent.Status, sent.MessageId, sent.LastError, sent.SentAt!.Value));
    }

    [Fact]
    public void Smtp_failures_are_classified_as_temporary_or_permanent()
    {
        Assert.True(SmtpEmailConnector.Classify(new SmtpCommandException(SmtpErrorCode.RecipientNotAccepted, SmtpStatusCode.MailboxBusy, "busy"))!.Transient);
        Assert.False(SmtpEmailConnector.Classify(new SmtpCommandException(SmtpErrorCode.RecipientNotAccepted, SmtpStatusCode.MailboxUnavailable, "no such user"))!.Transient);
        Assert.False(SmtpEmailConnector.Classify(new MailKit.Security.AuthenticationException("bad password"))!.Transient);
        Assert.True(SmtpEmailConnector.Classify(new System.Net.Sockets.SocketException())!.Transient);
        Assert.Null(SmtpEmailConnector.Classify(new InvalidOperationException()));
        var address = new MailboxAddress("", "user@example.com");
        Assert.False(SmtpEmailConnector.Classify(new SmtpUtf8AddressException(address, MimeKit.Utils.SmtpUtf8AddressError.Syntax))!.Transient);
    }

    [Fact]
    public async Task A_server_that_requires_authentication_is_a_permanent_failure()
    {
        await using var smtp = new FakeSmtpServer { MailReply = "530 5.7.0 Authentication required" };
        var account = new EmailAccount { Code = "SMTP", SmtpHost = "127.0.0.1", SmtpPort = smtp.Port, SmtpSecurity = SmtpSecurity.None };
        var email = new OutgoingEmail(new MailboxAddress("", "noreply@example.com"), [new MailboxAddress("", "customer@example.com")], [], [], null,
            "Subject", "Body", false, []);

        var failure = await Assert.ThrowsAsync<EmailSendException>(() => new SmtpEmailConnector(new EmailOptions()).SendAsync(account, email, CancellationToken.None));

        Assert.False(failure.Transient);
        Assert.Contains("Authentication required", failure.Message);
        Assert.Empty(smtp.Messages);
    }

    [Fact]
    public void Email_account_code_is_a_relation_to_the_accounts_and_only_on_text()
    {
        var model = MetadataCompiler.Compile(typeof(EmailAccount).Assembly, Package);
        var field = model.Tables.Single(t => t.Name == "mail_setup").Field("NotificationAccount");
        Assert.Equal("email_account", field.Relations.Single().Table.Name);
        var accounts = model.Tables.Single(t => t.Name == "email_account");
        Assert.False(accounts.DataPerCompany);
        Assert.True(accounts.Field(nameof(EmailAccount.SmtpPassword)).IsSecret);
        Assert.True(accounts.Field(nameof(EmailAccount.ClientSecret)).IsSecret);

        var bad = DynamicAssembly.Compile("t.mailbad", """
            namespace TMailBad;
            [Table("bad_setup")]
            public class BadSetup : SetupTable
            {
                [DotFoundry.Email.EmailAccountCode, Field("account")] public int Account { get; set; }
            }
            """, "TMailBad");
        var error = Assert.ThrowsAny<Exception>(() => MetadataCompiler.Compile(typeof(EmailAccount).Assembly, bad));
        Assert.Contains("DF0240", error.Message);
    }

    // --- Integration ----------------------------------------------------------------------------------------------------

    private sealed record Setup(ServiceProvider Provider, EnvironmentRuntime Environment, FakeTimeProvider Clock, FakeSmtpServer Smtp) : IAsyncDisposable
    {
        public MetadataModel Model => Environment.Models.Current;
        public TableMetadata Ticket => Model.Tables.Single(t => t.Name == "ticket");
        public PageMetadata Card => Model.FindPage("TMail.TicketCard")!;

        public AsyncServiceScope Session(string? company = PostgresFixture.Company) => PlatformServices.Session(Provider, Environment, company);

        public Task<EmailDispatchResult> DispatchAsync() => Provider.GetRequiredService<EmailDispatcher>().RunAsync(Environment);

        public async Task<PlatformDbContext> ContextAsync(string? company = null)
        {
            var context = await Session(company).ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
            context.CurrentCompany = company;
            return context;
        }

        public async ValueTask DisposeAsync()
        {
            await Smtp.DisposeAsync();
            await Provider.DisposeAsync();
        }
    }

    private async Task<Setup> StartAsync(Action<IServiceCollection>? configure = null)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        var provider = PlatformServices.Build(pg, clock, configure, Package);
        var registry = await PlatformServices.StartAsync(provider);
        var setup = new Setup(provider, registry.Default, clock, new FakeSmtpServer());
        await using var context = await setup.ContextAsync();
        await context.Set<EmailOutboxEntry>().ExecuteDeleteAsync();
        await context.Database.ExecuteSqlRawAsync("delete from t_mail.mail_setup; delete from t_mail.ticket");
        await context.Set<EmailAccount>().ExecuteDeleteAsync();
        await context.Set<EmailSetup>().ExecuteDeleteAsync();
        context.Add(new EmailAccount
        {
            Code = "SMTP", Name = "Local SMTP", Connector = EmailConnector.Smtp, FromAddress = "noreply@example.com", FromName = "DotFoundry",
            IsDefault = true, SmtpHost = "127.0.0.1", SmtpPort = setup.Smtp.Port, SmtpSecurity = SmtpSecurity.None, SmtpPassword = "s3cret!",
        });
        await context.SaveChangesAsync();
        return setup;
    }

    private static async Task<TableEntity> TicketAsync(Setup setup, string no, string email = "customer@example.com")
    {
        await using var session = setup.Session();
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        if (await FindTicketAsync(setup, no) is { } existing) return existing;
        var row = EntityTools.New(setup.Ticket);
        setup.Ticket.Field("No").SetValue(row, no);
        setup.Ticket.Field("Email").SetValue(row, email);
        await tables.SaveAsync(setup.Ticket, row, null);
        return row;
    }

    private static async Task<TableEntity?> FindTicketAsync(Setup setup, string no)
    {
        await using var context = await setup.ContextAsync(PostgresFixture.Company);
        return await context.Query(setup.Ticket).Cast<TableEntity>().AsNoTracking().FirstOrDefaultAsync(t => EF.Property<string>(t, "No") == no);
    }

    private static async Task RunAsync(Setup setup, string action, TableEntity ticket)
    {
        await using var session = setup.Session();
        var runner = session.ServiceProvider.GetRequiredService<PageActionRunner>();
        await runner.RunAsync(setup.Card, setup.Card.Actions.Single(a => a.Name == action), ActionTarget.Record(setup.Ticket, ticket.SystemId));
    }

    private static async Task<List<EmailOutboxEntry>> OutboxAsync(Setup setup)
    {
        await using var context = await setup.ContextAsync();
        return await context.Set<EmailOutboxEntry>().AsNoTracking().OrderBy(e => e.EntryNo).ToListAsync();
    }

    [Fact]
    public async Task An_action_queues_in_its_transaction_and_the_outbox_sends_it_by_smtp()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        var ticket = await TicketAsync(setup, "T1");

        // The action rolls back: no email remains. A bad address is DF0243 and leaves nothing either.
        var rolledBack = await Assert.ThrowsAsync<PlatformException>(() => RunAsync(setup, "NotifyThenFail", ticket));
        Assert.Contains("Rolled back.", rolledBack.Message);
        var bad = await Assert.ThrowsAsync<EmailException>(() => RunAsync(setup, "NotifyBadly", ticket));
        Assert.Equal(EmailErrors.InvalidAddress, bad.Code);
        Assert.Empty(await OutboxAsync(setup));

        await RunAsync(setup, "Notify", ticket);
        var entry = Assert.Single(await OutboxAsync(setup));
        Assert.Equal((EmailStatus.Queued, "SMTP", PostgresFixture.Company, "Ticket T1"), (entry.Status, entry.AccountCode, entry.Company, entry.Subject));
        Assert.Equal("customer@example.com", entry.To);
        Assert.Equal("\"Boss\" <boss@example.com>", entry.Cc);
        Assert.Equal((EmailBodyFormat.Html, 2), (entry.BodyFormat, entry.AttachmentCount));
        Assert.DoesNotContain("script", entry.Body);
        Assert.DoesNotContain("onclick", entry.Body);
        Assert.Equal("t_mail.ticket", entry.SourceTable);
        Assert.Equal(ticket.SystemId, entry.SourceRecord);
        Assert.Equal("No=T1", entry.SourceKey);

        // The mailbox password is encrypted in the database.
        await using (var context = await setup.ContextAsync())
        {
            var stored = await context.Database.SqlQueryRaw<string>("select smtp_password as \"Value\" from dotfoundry.email_account where code = 'SMTP'").SingleAsync();
            Assert.StartsWith(SecretValues.Prefix, stored);
            Assert.DoesNotContain("s3cret", stored);
        }

        var result = await setup.DispatchAsync();
        Assert.Equal(1, result.Sent);
        var message = Assert.Single(setup.Smtp.Messages);
        Assert.Equal("Ticket T1", message.Subject);
        Assert.Equal("noreply@example.com", message.From.Mailboxes.Single().Address);
        Assert.Equal(["customer@example.com"], message.To.Mailboxes.Select(m => m.Address));
        Assert.Equal(["boss@example.com"], message.Cc.Mailboxes.Select(m => m.Address));
        Assert.Contains("<b>there</b>", message.HtmlBody);
        var report = message.Attachments.OfType<MimePart>().Single(p => p.FileName == "report.txt");
        using (var content = new MemoryStream())
        {
            report.Content!.DecodeTo(content);
            Assert.Equal("report", Encoding.UTF8.GetString(content.ToArray()));
        }
        Assert.Contains(message.BodyParts.OfType<MimePart>(), p => p.ContentId == "logo");

        entry = Assert.Single(await OutboxAsync(setup));
        Assert.Equal((EmailStatus.Sent, 1), (entry.Status, entry.Attempts));
        Assert.Equal(message.MessageId, entry.MessageId);
        // The OnAfterEmailSent subscriber ran in the email's company.
        Assert.Equal("Sent " + entry.EntryNo, setup.Ticket.Field("Notified").GetValue((await FindTicketAsync(setup, "T1"))!));

        // Nothing left to send: the next pass does nothing.
        Assert.Equal(new EmailDispatchResult(0, 0, 0), await setup.DispatchAsync());
    }

    [Fact]
    public async Task Temporary_failures_retry_with_growing_waits_and_permanent_ones_fail_at_once()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        await using (var context = await setup.ContextAsync())
        {
            context.Add(new EmailSetup { MaxAttempts = 2 });
            await context.SaveChangesAsync();
        }
        var ticket = await TicketAsync(setup, "T2");
        setup.Smtp.RcptReply = "451 Try again later";
        await RunAsync(setup, "Notify", ticket);

        Assert.Equal(1, (await setup.DispatchAsync()).Retried);
        var entry = Assert.Single(await OutboxAsync(setup));
        Assert.Equal((EmailStatus.Queued, 1), (entry.Status, entry.Attempts));
        Assert.Equal(setup.Clock.GetUtcNow().AddMinutes(1), entry.NextAttemptAt);
        Assert.Contains("451", entry.LastError);
        Assert.Contains("(DF0247)", entry.LastError);
        // No retry before its time.
        Assert.Equal(new EmailDispatchResult(0, 0, 0), await setup.DispatchAsync());

        setup.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, (await setup.DispatchAsync()).Failed);
        entry = Assert.Single(await OutboxAsync(setup));
        Assert.Equal((EmailStatus.Failed, 2), (entry.Status, entry.Attempts));
        Assert.Equal("Failed", setup.Ticket.Field("Notified").GetValue((await FindTicketAsync(setup, "T2"))!));

        // A permanent rejection: failed on the first attempt.
        setup.Smtp.RcptReply = "550 No such user";
        var other = await TicketAsync(setup, "T3");
        await RunAsync(setup, "Notify", other);
        Assert.Equal(1, (await setup.DispatchAsync()).Failed);
        Assert.Equal((EmailStatus.Failed, 1), (await OutboxAsync(setup)).Select(e => (e.Status, e.Attempts)).Last());

        // "Retry" puts it back in the queue with zero attempts; with the server healthy, it is sent.
        setup.Smtp.RcptReply = "250 OK";
        await using (var session = setup.Session())
        {
            var model = setup.Model;
            var list = model.FindPage(typeof(EmailOutboxList).FullName!)!;
            var outbox = model.FindTable(typeof(EmailOutboxEntry))!;
            var ids = (await OutboxAsync(setup)).Select(e => e.SystemId).ToList();
            await session.ServiceProvider.GetRequiredService<PageActionRunner>().RunAsync(list, list.Actions.Single(a => a.Name == "Retry"), ActionTarget.Rows(outbox, ids));
        }
        Assert.All(await OutboxAsync(setup), e => Assert.Equal((EmailStatus.Queued, 0), (e.Status, e.Attempts)));
        Assert.Equal(2, (await setup.DispatchAsync()).Sent);
    }

    [Fact]
    public async Task Accounts_are_chosen_checked_and_a_disabled_one_keeps_its_emails_waiting()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        var ticket = await TicketAsync(setup, "T4");
        // A mailbox that does not exist is DF0242.
        await using (var session = setup.Session())
        {
            var tables = session.ServiceProvider.GetRequiredService<TableService>();
            var stored = await tables.FindAsync(setup.Ticket, ticket.SystemId);
            setup.Ticket.Field("Notified").SetValue(stored!.Entity, "NOPE");
            await tables.SaveAsync(setup.Ticket, stored.Entity, stored.Version);
        }
        var missing = await Assert.ThrowsAsync<EmailException>(() => RunAsync(setup, "NotifyWith", ticket));
        Assert.Equal(EmailErrors.AccountNotAvailable, missing.Code);

        // Without a default mailbox, enqueueing without a mailbox is DF0241.
        await using (var context = await setup.ContextAsync())
            await context.Set<EmailAccount>().ExecuteUpdateAsync(u => u.SetProperty(a => a.IsDefault, false));
        var none = await Assert.ThrowsAsync<EmailException>(() => RunAsync(setup, "Notify", ticket));
        Assert.Equal(EmailErrors.NoAccount, none.Code);

        // The mailbox from the extension's setup ([EmailAccountCode]) is used even if it is not the default.
        await using (var context = await setup.ContextAsync(PostgresFixture.Company))
        {
            var mailSetup = EntityTools.New(setup.Model.Tables.Single(t => t.Name == "mail_setup"));
            mailSetup.GetType().GetProperty("NotificationAccount")!.SetValue(mailSetup, "SMTP");
            context.Add(mailSetup);
            await context.SaveChangesAsync();
        }
        await RunAsync(setup, "Notify", ticket);

        // Disabled: queued email waits without using attempts.
        await using (var context = await setup.ContextAsync())
            await context.Set<EmailAccount>().ExecuteUpdateAsync(u => u.SetProperty(a => a.Enabled, false));
        Assert.Equal(new EmailDispatchResult(0, 0, 0), await setup.DispatchAsync());
        Assert.Equal((EmailStatus.Queued, 0), (await OutboxAsync(setup)).Select(e => (e.Status, e.Attempts)).Single());
        var disabled = await Assert.ThrowsAsync<EmailException>(() => RunAsync(setup, "Notify", ticket));
        Assert.Equal(EmailErrors.AccountNotAvailable, disabled.Code);

        // Enabled again, it is sent; a "Sending" stuck for more than 10 minutes goes back to the queue.
        await using (var context = await setup.ContextAsync())
        {
            await context.Set<EmailAccount>().ExecuteUpdateAsync(u => u.SetProperty(a => a.Enabled, true));
            var now = setup.Clock.GetUtcNow();
            await context.Set<EmailOutboxEntry>().ExecuteUpdateAsync(u => u.SetProperty(e => e.Status, EmailStatus.Sending).SetProperty(e => e.SendingSince, now.AddMinutes(-11)));
        }
        Assert.Equal(1, (await setup.DispatchAsync()).Sent);
    }

    [Fact]
    public async Task Two_dispatchers_at_once_send_each_email_once_and_respect_the_rate_limit()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        var ticket = await TicketAsync(setup, "T5");
        for (var i = 0; i < 6; i++) await RunAsync(setup, "Notify", ticket);
        await using (var context = await setup.ContextAsync())
            await context.Set<EmailAccount>().ExecuteUpdateAsync(u => u.SetProperty(a => a.MaxPerMinute, 4));

        var dispatcher = setup.Provider.GetRequiredService<EmailDispatcher>();
        var results = await Task.WhenAll(dispatcher.RunAsync(setup.Environment), dispatcher.RunAsync(setup.Environment));
        Assert.InRange(results.Sum(r => r.Sent), 1, 4);
        Assert.Equal(results.Sum(r => r.Sent), setup.Smtp.Messages.Count);
        Assert.Equal(setup.Smtp.Messages.Count, setup.Smtp.Messages.Select(m => m.MessageId).Distinct().Count());

        // One minute later the rest is sent.
        setup.Clock.Advance(TimeSpan.FromMinutes(1.1));
        await setup.DispatchAsync();
        setup.Clock.Advance(TimeSpan.FromMinutes(1.1));
        await setup.DispatchAsync();
        Assert.Equal(6, setup.Smtp.Messages.Count);
        Assert.All(await OutboxAsync(setup), e => Assert.Equal(EmailStatus.Sent, e.Status));

        // Cleanup deletes sent email older than the retention days, with its attachments.
        var retention = setup.Provider.GetRequiredService<EmailRetention>();
        await using var scope = setup.Session(null);
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        Assert.Equal(0, await retention.CleanAsync(factory, 90));
        setup.Clock.Advance(TimeSpan.FromDays(91));
        Assert.Equal(6, await retention.CleanAsync(factory, null));
        await using var check = await setup.ContextAsync();
        Assert.False(await check.Set<EmailOutboxAttachment>().AnyAsync());
    }

    /// <summary>
    /// Fake Microsoft Graph: Entra ID token, <c>sendMail</c>, drafts, attachments and upload sessions.
    /// </summary>
    private sealed class FakeGraph : HttpMessageHandler
    {
        public ConcurrentQueue<(string Method, string Path, string Body, string? Range)> Calls { get; } = new();
        public HttpStatusCode TokenStatus { get; set; } = HttpStatusCode.OK;
        public long Uploaded;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? string.Empty
                : path.StartsWith("/upload", StringComparison.Ordinal) ? $"{(await request.Content.ReadAsByteArrayAsync(cancellationToken)).Length} bytes"
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Calls.Enqueue((request.Method.Method, path, body, request.Content?.Headers.ContentRange?.ToString()));
            if (path.EndsWith("/oauth2/v2.0/token", StringComparison.Ordinal))
                return TokenStatus == HttpStatusCode.OK
                    ? Json(HttpStatusCode.OK, """{"access_token":"tok","expires_in":3600}""")
                    : Json(TokenStatus, """{"error":"invalid_client","error_description":"AADSTS7000215: Invalid client secret provided."}""");
            Assert.True(path.StartsWith("/upload", StringComparison.Ordinal) || request.Headers.Authorization?.Parameter == "tok");
            if (path.EndsWith("/sendMail", StringComparison.Ordinal)) return new HttpResponseMessage(HttpStatusCode.Accepted);
            if (path.EndsWith("/messages", StringComparison.Ordinal)) return Json(HttpStatusCode.Created, """{"id":"draft-1"}""");
            if (path.EndsWith("/createUploadSession", StringComparison.Ordinal)) return Json(HttpStatusCode.Created, """{"uploadUrl":"https://upload.test/upload/session-1"}""");
            if (path.StartsWith("/upload", StringComparison.Ordinal))
            {
                Uploaded += request.Content!.Headers.ContentLength ?? 0;
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            if (path.EndsWith("/attachments", StringComparison.Ordinal)) return Json(HttpStatusCode.Created, "{}");
            if (path.EndsWith("/send", StringComparison.Ordinal)) return new HttpResponseMessage(HttpStatusCode.Accepted);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    [Fact]
    public async Task Microsoft_graph_sends_small_emails_in_one_call_and_uploads_large_attachments()
    {
        var graph = new FakeGraph();
        var services = new ServiceCollection();
        services.AddHttpClient(EmailOptions.GraphHttpClient).ConfigurePrimaryHttpMessageHandler(() => graph);
        using var provider = services.BuildServiceProvider();
        var connector = new GraphEmailConnector(provider.GetRequiredService<IHttpClientFactory>(), new EmailOptions(), TimeProvider.System);
        var account = new EmailAccount { Code = "GRAPH", Connector = EmailConnector.MicrosoftGraph, FromAddress = "sales@contoso.test", TenantId = "tenant-1", ClientId = "client-1", ClientSecret = "secret", SaveToSentItems = false };
        OutgoingEmail Email(params OutgoingAttachment[] attachments) => new(new MailboxAddress("Sales", "sales@contoso.test"), [MailboxAddress.Parse("ana@example.com")], [], [], null, "Hello", "<p>Hi</p>", true, attachments);
        static OutgoingAttachment Attachment(string name, int size) => new(name, "application/pdf", null, size, _ => Task.FromResult<Stream>(new MemoryStream(new byte[size])));

        Assert.Null(await connector.SendAsync(account, Email(Attachment("small.pdf", 1000)), CancellationToken.None));
        var calls = graph.Calls.ToList();
        Assert.Equal(["/tenant-1/oauth2/v2.0/token", "/v1.0/users/sales%40contoso.test/sendMail"], calls.Select(c => c.Path));
        var payload = JsonNode.Parse(calls[1].Body)!;
        Assert.Equal("HTML", payload["message"]!["body"]!["contentType"]!.GetValue<string>());
        Assert.Equal("ana@example.com", payload["message"]!["toRecipients"]![0]!["emailAddress"]!["address"]!.GetValue<string>());
        Assert.Equal("small.pdf", payload["message"]!["attachments"]![0]!["name"]!.GetValue<string>());
        Assert.False(payload["saveToSentItems"]!.GetValue<bool>());

        // A 5 MB attachment: draft, the small one separately, the large one in chunks through an upload session, then
        // send. The token is reused.
        graph.Calls.Clear();
        var size = 5 * 1024 * 1024;
        Assert.Equal("draft-1", await connector.SendAsync(account, Email(Attachment("small.pdf", 10), Attachment("big.pdf", size)), CancellationToken.None));
        calls = graph.Calls.ToList();
        Assert.Equal("/v1.0/users/sales%40contoso.test/messages", calls[0].Path);
        Assert.Equal("/v1.0/users/sales%40contoso.test/messages/draft-1/attachments", calls[1].Path);
        Assert.EndsWith("/createUploadSession", calls[2].Path);
        Assert.Equal(size, graph.Uploaded);
        Assert.Equal($"bytes 0-{GraphEmailConnector.ChunkSize - 1}/{size}", calls[3].Range);
        Assert.Equal("/v1.0/users/sales%40contoso.test/messages/draft-1/send", calls[^1].Path);
        Assert.DoesNotContain(calls, c => c.Path.EndsWith("/token", StringComparison.Ordinal));

        // Rejected credentials: permanent. No tenant: DF0245.
        var rejected = new GraphEmailConnector(provider.GetRequiredService<IHttpClientFactory>(), new EmailOptions(), TimeProvider.System);
        graph.TokenStatus = HttpStatusCode.Unauthorized;
        var failure = await Assert.ThrowsAsync<EmailSendException>(() => rejected.SendAsync(account, Email(), CancellationToken.None));
        Assert.False(failure.Transient);
        Assert.Contains("Invalid client secret", failure.Message);
        var misconfigured = await Assert.ThrowsAsync<EmailException>(() => rejected.SendAsync(new EmailAccount { Code = "X", Connector = EmailConnector.MicrosoftGraph }, Email(), CancellationToken.None));
        Assert.Equal(EmailErrors.AccountMisconfigured, misconfigured.Code);
    }
}
