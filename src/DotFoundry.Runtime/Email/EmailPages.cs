using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Security;
using DotFoundry.Tables;
using MimeKit;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Email;

// Outgoing email pages: email accounts (list and card with "Send test email" and "Set as default"), the outbox (list and
// read-only card with "Retry", "Cancel" and "Show record"), the setup and the failed emails cue on the administrator's home.

[Page(UsageCategory.Administration), Caption("Email Accounts")]
public class EmailAccountList : ListPage<EmailAccount>
{
    protected override void Build(ListBuilder<EmailAccount> list)
    {
        list.Column(a => a.Code).Width(140);
        list.Column(a => a.Name);
        list.Column(a => a.Connector).Width(160);
        list.Column(a => a.FromAddress).Width(240);
        list.Column(a => a.IsDefault).Width(100);
        list.Column(a => a.Enabled).Width(100);
        list.Column(a => a.LastTestAt).Width(170);
        list.CardPage<EmailAccountCard>();
        list.OrderBy(a => a.Code);
    }

    [PageAction("Email Outbox", Icon = Icon.Send, Area = ActionArea.Navigation, Promoted = true)]
    public void Outbox(ActionContext<EmailAccount> context) => context.Open<EmailOutboxList>();
}

[Page(DelayedInsert = true), Caption("Email Account")]
public class EmailAccountCard : CardPage<EmailAccount>
{
    protected override void Build(CardBuilder<EmailAccount> card)
    {
        card.Group("General", g =>
        {
            g.Field(a => a.Code);
            g.Field(a => a.Name);
            g.Field(a => a.Connector);
            g.Field(a => a.FromAddress).Help("The sender of every email of this account. With Microsoft Graph it is also the mailbox that sends them.");
            g.Field(a => a.FromName);
            g.Field(a => a.IsDefault).ReadOnly().Help("The account used when an extension does not choose one. Change it with Set as default.");
            g.Field(a => a.Enabled).Help("A disabled account sends nothing: its emails wait in the outbox without using up attempts.");
            g.Field(a => a.MaxPerMinute).Help("At most this many emails a minute, to stay within the limits of the provider. 0 means no limit.");
        });
        card.Group("SMTP", g =>
        {
            g.Visible(a => a.Connector == EmailConnector.Smtp);
            g.Field(a => a.SmtpHost);
            g.Field(a => a.SmtpPort);
            g.Field(a => a.SmtpSecurity).Help("The certificate of the server is always checked.");
            g.Field(a => a.SmtpUserName);
            g.Field(a => a.SmtpPassword).Help("Stored encrypted. Type a new one to replace it.");
        });
        card.Group("Microsoft Graph", g =>
        {
            g.Visible(a => a.Connector == EmailConnector.MicrosoftGraph);
            g.Field(a => a.TenantId).Help("The directory (tenant) ID of the Entra ID application.");
            g.Field(a => a.ClientId).Help("The application (client) ID. It needs the Mail.Send application permission.");
            g.Field(a => a.ClientSecret).Help("Stored encrypted. Type a new one to replace it.");
            g.Field(a => a.SaveToSentItems);
        });
        card.Group("Test", g =>
        {
            g.Field(a => a.LastTestAt).ReadOnly();
            g.Field(a => a.LastTestResult).ReadOnly().FullWidth();
        });
        card.NewDialog(a => a.Code, a => a.Name, a => a.Connector, a => a.FromAddress, a => a.FromName);
    }

    /// <summary>Sends a test email to the current user right away, bypassing the outbox, and records the result on the account.</summary>
    [PageAction("Send test email", Icon = Icon.MailCheck, Promoted = true, Permission = "Modify",
        Tooltip = "Sends a test email to your own address now, without the outbox, and records the result.")]
    public async Task Test(EmailAccount account, ActionContext<EmailAccount> context, EmailDispatcher dispatcher, ICurrentUser user, IUserDirectory users, TimeProvider time)
    {
        var me = user.UserCode is { } code ? await users.FindAsync(code, context.CancellationToken) : null;
        if (me?.Email is not { Length: > 0 } address || !EmailAddresses.IsValid(address))
            throw new PlatformException(T("Your user has no email address to send the test to."));
        string result;
        try
        {
            var email = new OutgoingEmail(new MailboxAddress(account.FromName ?? string.Empty, account.FromAddress), [new MailboxAddress(me.Name, address)], [], [], null,
                T("DotFoundry test email · {0}", account.Code), T("This email was sent by the email account {0} to check its settings.", account.Code), false, []);
            if (!EmailAddresses.IsValid(account.FromAddress))
                throw new EmailException(EmailErrors.AccountMisconfigured, T("The email account {0} has no valid From address.", account.Code));
            await dispatcher.ConnectorOf(account).SendAsync(account, email, context.CancellationToken);
            result = T("Sent to {0}.", address);
        }
        catch (EmailSendException ex)
        {
            result = $"{ex.Message} ({EmailErrors.SendFailed})";
        }
        catch (EmailException ex)
        {
            result = ex.Message;
        }
        account.LastTestAt = time.GetUtcNow();
        account.LastTestResult = result.Length > 2048 ? result[..2048] : result;
        context.Message(result);
    }

    [PageAction("Set as default", Icon = Icon.Star, Permission = "Modify",
        Tooltip = "Makes this the account used when an extension does not choose one.")]
    public void SetDefault(EmailAccount account, ActionContext<EmailAccount> context)
    {
        foreach (var other in context.Data.Query<EmailAccount>().Where(a => a.IsDefault && a.Code != account.Code).ToList())
            other.IsDefault = false;
        account.IsDefault = true;
    }

    [PageAction("Email Outbox", Icon = Icon.Send, Area = ActionArea.Navigation)]
    public void Outbox(EmailAccount account, ActionContext<EmailAccount> context)
        => context.OpenFiltered<EmailOutboxList>(new() { [nameof(EmailOutboxEntry.AccountCode)] = account.Code });
}

[Page(UsageCategory.Administration), Caption("Email Outbox")]
public class EmailOutboxList : ListPage<EmailOutboxEntry>
{
    protected override void Build(ListBuilder<EmailOutboxEntry> list)
    {
        list.Column(e => e.EntryNo).Width(110);
        list.Column(e => e.Status).Control(FieldControl.Badge).Width(120);
        list.Column(e => e.Subject).Width(300);
        list.Column(e => e.To).Width(240);
        list.Column(e => e.AccountCode).Width(140);
        list.Column(e => e.Attempts).Width(100);
        list.Column(e => e.LastError).Width(280);
        list.Column(e => e.QueuedAt).Width(170);
        list.Column(e => e.SentAt).Width(170);
        list.Column(e => e.Company).Width(130);
        list.Column(e => e.SourceKey).Width(180);
        list.FilterField(e => e.SourceRecord);
        // A row opens its card, but the outbox does not offer "New": emails are only queued from code.
        list.OpensCard<EmailOutboxCard>(e => e.EntryNo);
        list.OrderBy(e => e.EntryNo, descending: true);
        list.View("Pending", v => v.Where(e => e.Status, "Queued|Sending"));
        list.View("Failed", v => v.Where(e => e.Status, "Failed"));
        list.View("Sent", v => v.Where(e => e.Status, "Sent"));
        list.Paging(PagingMode.InfiniteScroll);
        list.RefreshWhile(e => e.Status is EmailStatus.Queued or EmailStatus.Sending);
    }

    [PageAction("Retry", Icon = Icon.RotateCw, Promoted = true, Permission = "Modify",
        Tooltip = "Queues the selected failed or cancelled emails again, with their attempts back to zero.")]
    public void Retry(IQueryable<EmailOutboxEntry> selected, ActionContext<EmailOutboxEntry> context, IServiceProvider services, TimeProvider time)
        => EmailOutboxActions.Retry(selected, context, services, time);

    [PageAction("Cancel", Icon = Icon.Ban, Permission = "Modify", Confirm = "Cancel {count} queued email(s)? They will not be sent.",
        Tooltip = "The selected queued emails are not sent.")]
    public void Cancel(IQueryable<EmailOutboxEntry> selected, ActionContext<EmailOutboxEntry> context)
        => EmailOutboxActions.Cancel(selected, context);

    [PageAction("Show record", Icon = Icon.ExternalLink, Area = ActionArea.Navigation, Enabled = nameof(HasSource),
        Tooltip = "Opens the record the email is about.")]
    public void ShowRecord(EmailOutboxEntry entry, ActionContext<EmailOutboxEntry> context, IServiceProvider services)
        => EmailOutboxActions.ShowRecord(entry, context, services);

    public bool HasSource(EmailOutboxEntry entry) => entry.SourceRecord is not null;
}

[Page, Caption("Email Outbox Entry")]
public class EmailOutboxCard : CardPage<EmailOutboxEntry>
{
    protected override void Build(CardBuilder<EmailOutboxEntry> card)
    {
        card.Editable(_ => false, "The emails of the outbox cannot be changed; retry or cancel them.");
        card.Group("General", g =>
        {
            g.Field(e => e.EntryNo);
            g.Field(e => e.Status).Control(FieldControl.Badge);
            g.Field(e => e.AccountCode);
            g.Field(e => e.Subject).FullWidth();
            g.Field(e => e.To).FullWidth();
            g.Field(e => e.Cc).FullWidth();
            g.Field(e => e.Bcc).FullWidth();
            g.Field(e => e.ReplyTo);
            g.Field(e => e.BodyFormat);
        });
        card.Group("Body", g => g.Field(e => e.Body).Control(FieldControl.Textarea).FullWidth());
        card.Part<EmailOutboxAttachmentsPart>().Caption("Attachments").Link<EmailOutboxAttachment>(a => a.EntryNo, e => e.EntryNo);
        card.Group("Delivery", g =>
        {
            g.Field(e => e.QueuedAt);
            g.Field(e => e.QueuedBy);
            g.Field(e => e.Attempts);
            g.Field(e => e.NextAttemptAt);
            g.Field(e => e.SentAt);
            g.Field(e => e.MessageId);
            g.Field(e => e.LastError).FullWidth();
        });
        card.Group("Origin", g =>
        {
            g.Field(e => e.Company);
            g.Field(e => e.SourceTable);
            g.Field(e => e.SourceKey);
        });
    }

    [PageAction("Retry", Icon = Icon.RotateCw, Promoted = true, Permission = "Modify", Enabled = nameof(CanRetry),
        Tooltip = "Queues the email again, with its attempts back to zero.")]
    public void Retry(EmailOutboxEntry entry, ActionContext<EmailOutboxEntry> context, IServiceProvider services, TimeProvider time)
        => EmailOutboxActions.Retry(new[] { entry }.AsQueryable(), context, services, time);

    [PageAction("Cancel", Icon = Icon.Ban, Permission = "Modify", Enabled = nameof(CanCancel), Confirm = "Cancel this email? It will not be sent.")]
    public void Cancel(EmailOutboxEntry entry, ActionContext<EmailOutboxEntry> context)
        => EmailOutboxActions.Cancel(new[] { entry }.AsQueryable(), context);

    [PageAction("Show record", Icon = Icon.ExternalLink, Area = ActionArea.Navigation, Promoted = true, Enabled = nameof(HasSource),
        Tooltip = "Opens the record the email is about.")]
    public void ShowRecord(EmailOutboxEntry entry, ActionContext<EmailOutboxEntry> context, IServiceProvider services)
        => EmailOutboxActions.ShowRecord(entry, context, services);

    public bool CanRetry(EmailOutboxEntry entry) => entry.Status is EmailStatus.Failed or EmailStatus.Cancelled;
    public bool CanCancel(EmailOutboxEntry entry) => entry.Status == EmailStatus.Queued;
    public bool HasSource(EmailOutboxEntry entry) => entry.SourceRecord is not null;
}

[Page, Caption("Email Attachments")]
public class EmailOutboxAttachmentsPart : ListPartPage<EmailOutboxAttachment>
{
    protected override void Build(ListBuilder<EmailOutboxAttachment> list)
    {
        list.Column(a => a.File).Control(FieldControl.File).Width(220);
        list.Column(a => a.ContentType).Width(180);
        list.Column(a => a.Size).Width(120);
        list.Column(a => a.ContentId).Width(140);
        list.OrderBy(a => a.LineNo);
    }
}

[Page(UsageCategory.Administration), Caption("Email Setup")]
public class EmailSetupCard : SetupPage<EmailSetup>
{
    protected override void Build(CardBuilder<EmailSetup> card)
    {
        card.Group("General", g =>
        {
            g.Field(s => s.MaxAttempts).Help("A temporary failure is retried after 1, 5, 15, 60 and 240 minutes until this many attempts; then the email is failed.");
            g.Field(s => s.RetentionDays).Help("Sent and cancelled emails older than this are deleted every night with their attachments. 0 keeps them forever. Failed emails stay.");
        });
    }

    [PageAction("Email Accounts", Icon = Icon.Mail, Area = ActionArea.Navigation, Promoted = true)]
    public void Accounts(ActionContext<EmailSetup> context) => context.Open<EmailAccountList>();

    [PageAction("Email Outbox", Icon = Icon.Send, Area = ActionArea.Navigation)]
    public void Outbox(ActionContext<EmailSetup> context) => context.Open<EmailOutboxList>();
}

internal static class EmailOutboxActions
{
    public static void Retry(IQueryable<EmailOutboxEntry> selected, ActionContext context, IServiceProvider services, TimeProvider time)
    {
        var count = 0;
        foreach (var entry in selected.Where(e => e.Status == EmailStatus.Failed || e.Status == EmailStatus.Cancelled).ToList())
        {
            entry.Status = EmailStatus.Queued;
            entry.Attempts = 0;
            entry.NextAttemptAt = time.GetUtcNow();
            entry.LastError = null;
            count++;
        }
        if (count > 0 && services.GetService<EmailDispatcher>() is { } dispatcher && ExtensionExecution.Current is { } execution)
            execution.Db.OnCommitted(dispatcher.Wake);
        context.Message(count == 0 ? T("Only failed or cancelled emails can be retried.") : T("{0} email(s) queued again.", count));
    }

    public static void Cancel(IQueryable<EmailOutboxEntry> selected, ActionContext context)
    {
        var count = 0;
        foreach (var entry in selected.Where(e => e.Status == EmailStatus.Queued).ToList())
        {
            entry.Status = EmailStatus.Cancelled;
            entry.NextAttemptAt = null;
            count++;
        }
        context.Message(count == 0 ? T("Only queued emails can be cancelled.") : T("{0} email(s) cancelled.", count));
    }

    /// <summary>Opens the card of the email's record: the one its list opens, or the table's first card.</summary>
    public static void ShowRecord(EmailOutboxEntry entry, ActionContext context, IServiceProvider services)
    {
        var model = ExtensionExecution.Required.Db.Metadata;
        var table = model.Tables.FirstOrDefault(t => t.QualifiedName == entry.SourceTable && !t.IsExtension)
            ?? throw new PlatformException(T("The table {0} is no longer installed.", entry.SourceTable ?? string.Empty));
        var cards = model.Pages.Where(p => p.Kind == PageKind.Card && p.Table == table && !p.IsPublic).ToList();
        var fromList = model.Pages.Where(p => p.Kind == PageKind.List && p.Table == table).Select(p => p.Layout.CardPageType).FirstOrDefault(t => t is not null);
        var card = cards.FirstOrDefault(p => p.ClrType == fromList) ?? cards.FirstOrDefault()
            ?? throw new PlatformException(T("The table {0} has no card page.", entry.SourceTable ?? string.Empty));
        context.Open(card.ClrType, entry.SourceRecord);
    }
}

/// <summary>Failed emails, on the administrator's home.</summary>
[Caption("Failed emails")]
public class FailedEmailsCue : CueWidget<EmailOutboxEntry>
{
    protected override void Build(CueBuilder<EmailOutboxEntry> cue) => cue
        .Where(e => e.Status, FilterOperator.Equals, EmailStatus.Failed)
        .Icon(Icon.MailX)
        .Description("In the email outbox")
        .OpensPage<EmailOutboxList>();
}

/// <summary>View the outbox and retry or cancel its emails.</summary>
[PermissionSet("EMAIL-VIEW", "View the email outbox")]
public sealed class EmailViewPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions
        .Table<EmailOutboxEntry>(TablePermission.Read | TablePermission.Modify)
        .Table<EmailOutboxAttachment>(TablePermission.Read)
        .Table<EmailAccount>(TablePermission.Read)
        .Page<EmailOutboxList>()
        .Page<EmailOutboxCard>()
        .Page<EmailOutboxAttachmentsPart>();
}

/// <summary>Also the email accounts (with their credentials) and the email setup.</summary>
[PermissionSet("EMAIL-ADMIN", "Email accounts and outbox")]
public sealed class EmailAdminPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions
        .Table<EmailAccount>(TablePermission.All)
        .Table<EmailOutboxEntry>(TablePermission.All)
        .Table<EmailOutboxAttachment>(TablePermission.All)
        .Table<EmailSetup>(TablePermission.All)
        .Page<EmailAccountList>()
        .Page<EmailAccountCard>()
        .Page<EmailOutboxList>()
        .Page<EmailOutboxCard>()
        .Page<EmailOutboxAttachmentsPart>()
        .Page<EmailSetupCard>();
}
