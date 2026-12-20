using System.ComponentModel.DataAnnotations;
using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Runtime.Email;
using DotFoundry.Runtime.Environments;
using DotFoundry.Security;
using DotFoundry.Tables;
using MimeKit;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Platform;

// The instance's own email in the Admin center, for platform staff: the account system emails go out through, their
// templates per language and their outbox. Virtual tables over the control plane (SystemEmailService). See docs/email.md.

/// <summary>The instance email account and outbox setup, as the Admin center shows them.</summary>
[Table("platform_instance_email", Type = TableType.Virtual), Caption("Instance Email")]
public class PlatformInstanceEmail : SetupTable
{
    [Field("enabled"), Caption("Enabled")]
    public bool Enabled { get; set; }

    [Field("connector"), Caption("Connector")]
    public EmailConnector Connector { get; set; }

    [MaxLength(250), Field("from_address"), Caption("From Address")]
    public string FromAddress { get; set; } = string.Empty;

    [MaxLength(100), Field("from_name"), Caption("From Name")]
    public string? FromName { get; set; }

    [MinValue(0), Field("max_per_minute"), Caption("Max. Emails per Minute")]
    public int MaxPerMinute { get; set; }

    [MaxLength(250), Field("smtp_host"), Caption("Server")]
    public string? SmtpHost { get; set; }

    [MinValue(0), MaxValue(65535), Field("smtp_port"), Caption("Port")]
    public int SmtpPort { get; set; } = 587;

    [Field("smtp_security"), Caption("Security")]
    public SmtpSecurity SmtpSecurity { get; set; } = SmtpSecurity.StartTls;

    [MaxLength(250), Field("smtp_user_name"), Caption("User Name")]
    public string? SmtpUserName { get; set; }

    /// <summary>Write-only: a new password. It is stored encrypted.</summary>
    [MaxLength(250), Field("smtp_password"), Caption("Password")]
    public string? SmtpPassword { get; set; }

    [Field("has_smtp_password"), Caption("Has password")]
    public bool HasSmtpPassword { get; set; }

    [MaxLength(100), Field("tenant_id"), Caption("Tenant ID")]
    public string? TenantId { get; set; }

    [MaxLength(100), Field("client_id"), Caption("Client ID")]
    public string? ClientId { get; set; }

    /// <summary>Write-only: a new client secret. It is stored encrypted.</summary>
    [MaxLength(250), Field("client_secret"), Caption("Client Secret")]
    public string? ClientSecret { get; set; }

    [Field("has_client_secret"), Caption("Has client secret")]
    public bool HasClientSecret { get; set; }

    [Field("save_to_sent_items"), Caption("Save to Sent Items")]
    public bool SaveToSentItems { get; set; } = true;

    [MinValue(1), MaxValue(20), Field("max_attempts"), Caption("Max. Attempts")]
    public int MaxAttempts { get; set; } = EmailDefaults.MaxAttempts;

    [MinValue(0), Field("retention_days"), Caption("Keep Sent Emails (Days)")]
    public int RetentionDays { get; set; } = EmailDefaults.RetentionDays;

    [Field("last_test_at"), Caption("Last Test At")]
    public DateTimeOffset? LastTestAt { get; set; }

    [MaxLength(2048), Field("last_test_result"), Caption("Last Test Result")]
    public string? LastTestResult { get; set; }
}

/// <summary>
/// "Instance Email": the account the instance sends its own emails through (password reset, welcome…). Without it, those
/// emails are not offered.
/// </summary>
[Page(UsageCategory.Administration), Caption("Instance Email"), AdminCenterPage]
public class PlatformInstanceEmailCard : SetupPage<PlatformInstanceEmail>
{
    protected override void Build(CardBuilder<PlatformInstanceEmail> card)
    {
        card.Group("General", g =>
        {
            g.Description("The account the instance sends its own emails through: password reset links, welcome emails and security notices. Environments keep their own email accounts.");
            g.Field(e => e.Enabled).Help("While it is off, no system email is sent and the sign-in screen does not offer to reset a forgotten password.");
            g.Field(e => e.Connector);
            g.Field(e => e.FromAddress).Help("The sender of every system email. With Microsoft Graph it is also the mailbox that sends them.");
            g.Field(e => e.FromName).Help("Empty: the email address only.");
            g.Field(e => e.MaxPerMinute).Help("At most this many emails a minute, to stay within the limits of the provider. 0 means no limit.");
        });
        card.Group("SMTP", g =>
        {
            g.Visible(e => e.Connector == EmailConnector.Smtp);
            g.Field(e => e.SmtpHost);
            g.Field(e => e.SmtpPort);
            g.Field(e => e.SmtpSecurity).Help("The certificate of the server is always checked.");
            g.Field(e => e.SmtpUserName);
            g.Field(e => e.SmtpPassword).Control(FieldControl.Password).Help("Stored encrypted and never shown. Type a new one to replace it.");
            g.Field(e => e.HasSmtpPassword).ReadOnly();
        });
        card.Group("Microsoft Graph", g =>
        {
            g.Visible(e => e.Connector == EmailConnector.MicrosoftGraph);
            g.Field(e => e.TenantId).Help("The directory (tenant) ID of the Entra ID application.");
            g.Field(e => e.ClientId).Help("The application (client) ID. It needs the Mail.Send application permission.");
            g.Field(e => e.ClientSecret).Control(FieldControl.Password).Help("Stored encrypted and never shown. Type a new one to replace it.");
            g.Field(e => e.HasClientSecret).ReadOnly();
            g.Field(e => e.SaveToSentItems);
        });
        card.Group("Outbox", g =>
        {
            g.Field(e => e.MaxAttempts).Help("A temporary failure is retried after 1, 5, 15, 60 and 240 minutes until this many attempts; then the email is failed.");
            g.Field(e => e.RetentionDays).Help("Sent and cancelled emails older than this are deleted every night. 0 keeps them forever. Failed emails stay.");
        });
        card.Group("Test", g =>
        {
            g.Field(e => e.LastTestAt).ReadOnly();
            g.Field(e => e.LastTestResult).ReadOnly().FullWidth();
        });
    }

    /// <summary>Sends a test email to the current user right away, bypassing the outbox, and records the result.</summary>
    [PageAction("Send test email", Icon = Icon.MailCheck, Promoted = true, Tooltip = "Sends a test email to your own address now, without the outbox, and records the result.")]
    public async Task Test(PlatformInstanceEmail settings, ActionContext<PlatformInstanceEmail> context, SystemEmailService emails, EmailDispatcher dispatcher,
        IAdminCenterAccess access, ICurrentUser user, IUserDirectory users, TimeProvider time)
    {
        access.Scope(user).RequireStaff();
        var me = user.UserCode is { } code ? await users.FindAsync(code, context.CancellationToken) : null;
        if (me?.Email is not { Length: > 0 } address || !EmailAddresses.IsValid(address))
            throw new PlatformException(T("Your user has no email address to send the test to."));
        var (account, _) = await emails.ReadSettingsAsync(context.CancellationToken);
        string result;
        try
        {
            if (account is null || !EmailAddresses.IsValid(account.FromAddress))
                throw new EmailException(EmailErrors.AccountMisconfigured, T("The instance email has no valid From address."));
            var email = new OutgoingEmail(new MailboxAddress(account.FromName ?? string.Empty, account.FromAddress), [new MailboxAddress(me.Name, address)], [], [], null,
                T("Test email from {0}", emails.InstanceName),
                T("This email was sent by the instance email account to check its settings."), false, []);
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
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            result = EmailDispatcher.Unreadable(SystemEmailService.AccountCode, ex);
        }
        var now = time.GetUtcNow();
        var text = result.Length > 2048 ? result[..2048] : result;
        await emails.SaveSettingsAsync((a, _) =>
        {
            a.LastTestAt = now;
            a.LastTestResult = text;
        }, context.CancellationToken);
        context.Message(result);
    }

    [PageAction("Email templates", Icon = Icon.FileText, Area = ActionArea.Navigation, Promoted = true)]
    public void Templates(ActionContext<PlatformInstanceEmail> context) => context.Open<PlatformSystemEmailTemplateList>();

    [PageAction("Email outbox", Icon = Icon.Send, Area = ActionArea.Navigation)]
    public void Outbox(ActionContext<PlatformInstanceEmail> context) => context.Open<PlatformInstanceEmailOutboxList>();
}

/// <summary>The instance email settings: only platform staff see and change them.</summary>
public sealed class PlatformInstanceEmailSource(SystemEmailService emails, IAdminCenterAccess access, ICurrentUser user) : TableSource<PlatformInstanceEmail>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Modify;

    public override bool CanAccess(ICurrentUser user) => access.Scope(user).IsStaff;

    public override async Task<IReadOnlyList<PlatformInstanceEmail>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => [await RowAsync(cancellationToken)];

    public override async Task<PlatformInstanceEmail> ModifyAsync(PlatformInstanceEmail row, CancellationToken cancellationToken)
    {
        access.Scope(user).RequireStaff();
        await emails.SaveSettingsAsync((account, setup) =>
        {
            account.Enabled = row.Enabled;
            account.Connector = row.Connector;
            account.FromAddress = row.FromAddress.Trim();
            account.FromName = string.IsNullOrWhiteSpace(row.FromName) ? null : row.FromName.Trim();
            account.MaxPerMinute = row.MaxPerMinute;
            account.SmtpHost = string.IsNullOrWhiteSpace(row.SmtpHost) ? null : row.SmtpHost.Trim();
            account.SmtpPort = row.SmtpPort;
            account.SmtpSecurity = row.SmtpSecurity;
            account.SmtpUserName = string.IsNullOrWhiteSpace(row.SmtpUserName) ? null : row.SmtpUserName.Trim();
            if (!string.IsNullOrEmpty(row.SmtpPassword)) account.SmtpPassword = row.SmtpPassword;
            account.TenantId = string.IsNullOrWhiteSpace(row.TenantId) ? null : row.TenantId.Trim();
            account.ClientId = string.IsNullOrWhiteSpace(row.ClientId) ? null : row.ClientId.Trim();
            if (!string.IsNullOrEmpty(row.ClientSecret)) account.ClientSecret = row.ClientSecret;
            account.SaveToSentItems = row.SaveToSentItems;
            setup.MaxAttempts = row.MaxAttempts;
            setup.RetentionDays = row.RetentionDays;
        }, cancellationToken);
        return await RowAsync(cancellationToken);
    }

    private async Task<PlatformInstanceEmail> RowAsync(CancellationToken cancellationToken)
    {
        var (account, setup) = await emails.ReadSettingsAsync(cancellationToken);
        var row = new PlatformInstanceEmail
        {
            MaxAttempts = setup?.MaxAttempts ?? EmailDefaults.MaxAttempts,
            RetentionDays = setup?.RetentionDays ?? EmailDefaults.RetentionDays,
        };
        if (account is null) return row;
        row.Enabled = account.Enabled;
        row.Connector = account.Connector;
        row.FromAddress = account.FromAddress;
        row.FromName = account.FromName;
        row.MaxPerMinute = account.MaxPerMinute;
        row.SmtpHost = account.SmtpHost;
        row.SmtpPort = account.SmtpPort;
        row.SmtpSecurity = account.SmtpSecurity;
        row.SmtpUserName = account.SmtpUserName;
        row.HasSmtpPassword = !string.IsNullOrEmpty(account.SmtpPassword);
        row.TenantId = account.TenantId;
        row.ClientId = account.ClientId;
        row.HasClientSecret = !string.IsNullOrEmpty(account.ClientSecret);
        row.SaveToSentItems = account.SaveToSentItems;
        row.LastTestAt = account.LastTestAt;
        row.LastTestResult = account.LastTestResult;
        row.SystemModifiedAt = account.SystemModifiedAt;
        return row;
    }
}

/// <summary>A system email template in one language, as the Admin center shows it.</summary>
[Table("platform_system_email_template", Type = TableType.Virtual), Caption("System Email Template")]
public class PlatformSystemEmailTemplate : TableEntity
{
    [Key, MaxLength(50), Field("code"), Caption("Template")]
    public string Code { get; set; } = string.Empty;

    [Key, MaxLength(10), Field("language"), Caption("Language")]
    public string Language { get; set; } = string.Empty;

    [MaxLength(100), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(250), Field("subject"), Caption("Subject")]
    public string Subject { get; set; } = string.Empty;

    [MaxLength(20000), Field("body"), Caption("Body")]
    public string Body { get; set; } = string.Empty;

    [MaxLength(500), Field("placeholders"), Caption("Placeholders")]
    public string Placeholders { get; set; } = string.Empty;

    [Field("customized"), Caption("Customized")]
    public bool Customized { get; set; }
}

/// <summary>"System email templates": the text of each system email in each language, which staff can change.</summary>
[Page(UsageCategory.Administration), Caption("System Email Templates"), AdminCenterPage]
public class PlatformSystemEmailTemplateList : ListPage<PlatformSystemEmailTemplate>
{
    protected override void Build(ListBuilder<PlatformSystemEmailTemplate> list)
    {
        list.Column(t => t.Name).Width(220);
        list.Column(t => t.Language).Width(110);
        list.Column(t => t.Subject);
        list.Column(t => t.Customized).Width(130);
        list.CardPage<PlatformSystemEmailTemplateCard>();
        list.OrderBy(t => t.Code);
    }
}

[Page, Caption("System Email Template"), AdminCenterPage]
public class PlatformSystemEmailTemplateCard : CardPage<PlatformSystemEmailTemplate>
{
    protected override void Build(CardBuilder<PlatformSystemEmailTemplate> card)
    {
        card.Group("General", g =>
        {
            g.Description("The email is drawn with the name and the main color of the instance (Branding). The body is Markdown: **bold**, *italic*, [text](address), lines starting with - for a list, and a paragraph that is only a link becomes a button.");
            g.Field(t => t.Name).ReadOnly();
            g.Field(t => t.Code).ReadOnly();
            g.Field(t => t.Language).ReadOnly();
            g.Field(t => t.Customized).ReadOnly().Help("Whether the text was changed here. Restore original goes back to the built-in text.");
            g.Field(t => t.Placeholders).ReadOnly().FullWidth().Help("Write them between double braces in the subject or the body; each is replaced by its value when the email is sent.");
            g.Field(t => t.Subject).FullWidth();
            g.Field(t => t.Body).Control(FieldControl.Textarea).FullWidth();
        });
    }

    [PageAction("Send test to me", Icon = Icon.MailCheck, Promoted = true,
        Tooltip = "Queues this template to your own address, with each placeholder showing its name.")]
    public async Task Test(PlatformSystemEmailTemplate template, ActionContext<PlatformSystemEmailTemplate> context, SystemEmailService emails,
        IAdminCenterAccess access, ICurrentUser user, IUserDirectory users)
    {
        access.Scope(user).RequireStaff();
        var me = user.UserCode is { } code ? await users.FindAsync(code, context.CancellationToken) : null;
        if (me?.Email is not { Length: > 0 } address || !EmailAddresses.IsValid(address))
            throw new PlatformException(T("Your user has no email address to send the test to."));
        await emails.SendAsync(template.Code, new SystemEmailRecipient(address, me.Name, template.Language), emails.SampleValues(emails.Template(template.Code)), context.CancellationToken);
        context.Message(T("Queued to {0}. It arrives in a moment.", address));
    }

    [PageAction("Restore original", Icon = Icon.RotateCcw, Destructive = true, Enabled = nameof(IsCustomized), Confirm = "The subject and the body go back to the built-in text.")]
    public async Task Restore(PlatformSystemEmailTemplate template, ActionContext<PlatformSystemEmailTemplate> context, SystemEmailService emails, IAdminCenterAccess access, ICurrentUser user)
    {
        access.Scope(user).RequireStaff();
        await emails.RestoreAsync(template.Code, template.Language, context.CancellationToken);
        context.Message(T("The template is back to its original text."));
    }

    public bool IsCustomized(PlatformSystemEmailTemplate template) => template.Customized;
}

/// <summary>The system email templates: only platform staff see and change them.</summary>
public sealed class PlatformSystemEmailTemplateSource(SystemEmailService emails, IAdminCenterAccess access, ICurrentUser user) : TableSource<PlatformSystemEmailTemplate>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Modify;

    public override bool CanAccess(ICurrentUser user) => access.Scope(user).IsStaff;

    public override async Task<IReadOnlyList<PlatformSystemEmailTemplate>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => [.. (await emails.ListAsync(cancellationToken)).Select(Row)];

    public override async Task<PlatformSystemEmailTemplate> ModifyAsync(PlatformSystemEmailTemplate row, CancellationToken cancellationToken)
    {
        access.Scope(user).RequireStaff();
        await emails.SaveAsync(row.Code, row.Language, row.Subject, row.Body, cancellationToken);
        return Row(await emails.TextAsync(row.Code, row.Language, cancellationToken));
    }

    private static PlatformSystemEmailTemplate Row(SystemEmailText text) => new()
    {
        Code = text.Template.Code,
        Language = text.Language,
        Name = SystemEmailService.WithCulture(text.Language, () => Of(text.Template.Texts, text.Template.Name)),
        Subject = text.Subject,
        Body = text.Body,
        Placeholders = string.Join(", ", text.Template.AllPlaceholders.Select(p => "{{" + p + "}}")),
        Customized = text.Customized,
        SystemModifiedAt = text.ModifiedAt ?? default,
    };
}

/// <summary>An email of the instance outbox, as the Admin center shows it.</summary>
[Table("platform_instance_email_outbox", Type = TableType.Virtual), Caption("Instance Email Outbox Entry")]
public class PlatformInstanceEmailOutboxEntry : TableEntity
{
    [Key, Field("entry_no"), Caption("Entry No.")]
    public int EntryNo { get; set; }

    [Field("status"), Caption("Status")]
    public EmailStatus Status { get; set; }

    [MaxLength(50), Field("template"), Caption("Template")]
    public string? Template { get; set; }

    [MaxLength(250), Field("subject"), Caption("Subject")]
    public string Subject { get; set; } = string.Empty;

    [MaxLength(2048), Field("to_addresses"), Caption("To")]
    public string To { get; set; } = string.Empty;

    [Field("attempts"), Caption("Attempts")]
    public int Attempts { get; set; }

    [Field("next_attempt_at"), Caption("Next Attempt At")]
    public DateTimeOffset? NextAttemptAt { get; set; }

    [MaxLength(2048), Field("last_error"), Caption("Last Error")]
    public string? LastError { get; set; }

    [Field("queued_at"), Caption("Queued At")]
    public DateTimeOffset QueuedAt { get; set; }

    [Field("sent_at"), Caption("Sent At")]
    public DateTimeOffset? SentAt { get; set; }

    [MaxLength(250), Field("message_id"), Caption("Message ID")]
    public string? MessageId { get; set; }
}

/// <summary>"Instance email outbox": the system emails, newest first.</summary>
[Page(UsageCategory.Administration), Caption("Instance Email Outbox"), AdminCenterPage]
public class PlatformInstanceEmailOutboxList : ListPage<PlatformInstanceEmailOutboxEntry>
{
    protected override void Build(ListBuilder<PlatformInstanceEmailOutboxEntry> list)
    {
        list.Column(e => e.EntryNo).Width(110);
        list.Column(e => e.Status).Control(FieldControl.Badge).Width(120);
        list.Column(e => e.Template).Width(170);
        list.Column(e => e.Subject).Width(300);
        list.Column(e => e.To).Width(240);
        list.Column(e => e.Attempts).Width(100);
        list.Column(e => e.LastError).Width(280);
        list.Column(e => e.QueuedAt).Width(170);
        list.Column(e => e.SentAt).Width(170);
        list.OpensCard<PlatformInstanceEmailOutboxCard>(e => e.EntryNo);
        list.OrderBy(e => e.EntryNo, descending: true);
        list.View("Pending", v => v.Where(e => e.Status, "Queued|Sending"));
        list.View("Failed", v => v.Where(e => e.Status, "Failed"));
        list.View("Sent", v => v.Where(e => e.Status, "Sent"));
    }

    [PageAction("Retry", Icon = Icon.RotateCw, Promoted = true, Tooltip = "Queues the selected failed or cancelled emails again, with their attempts back to zero.")]
    public async Task Retry(IQueryable<PlatformInstanceEmailOutboxEntry> selected, ActionContext<PlatformInstanceEmailOutboxEntry> context, SystemEmailService emails,
        IAdminCenterAccess access, ICurrentUser user)
    {
        access.Scope(user).RequireStaff();
        var count = await emails.RetryAsync([.. selected.Select(e => e.EntryNo)], context.CancellationToken);
        context.Message(count == 0 ? T("Only failed or cancelled emails can be retried.") : T("{0} email(s) queued again.", count));
    }

    [PageAction("Cancel", Icon = Icon.Ban, Confirm = "Cancel {count} queued email(s)? They will not be sent.", Tooltip = "The selected queued emails are not sent.")]
    public async Task Cancel(IQueryable<PlatformInstanceEmailOutboxEntry> selected, ActionContext<PlatformInstanceEmailOutboxEntry> context, SystemEmailService emails,
        IAdminCenterAccess access, ICurrentUser user)
    {
        access.Scope(user).RequireStaff();
        var count = await emails.CancelAsync([.. selected.Select(e => e.EntryNo)], context.CancellationToken);
        context.Message(count == 0 ? T("Only queued emails can be cancelled.") : T("{0} email(s) cancelled.", count));
    }
}

[Page, Caption("Instance Email Outbox Entry"), AdminCenterPage]
public class PlatformInstanceEmailOutboxCard : CardPage<PlatformInstanceEmailOutboxEntry>
{
    protected override void Build(CardBuilder<PlatformInstanceEmailOutboxEntry> card)
    {
        card.Editable(_ => false, "The emails of the outbox cannot be changed; retry or cancel them.");
        card.Group("General", g =>
        {
            g.Field(e => e.EntryNo);
            g.Field(e => e.Status).Control(FieldControl.Badge);
            g.Field(e => e.Template);
            g.Field(e => e.Subject).FullWidth();
            g.Field(e => e.To).FullWidth();
        });
        card.Group("Delivery", g =>
        {
            g.Field(e => e.QueuedAt);
            g.Field(e => e.Attempts);
            g.Field(e => e.NextAttemptAt);
            g.Field(e => e.SentAt);
            g.Field(e => e.MessageId);
            g.Field(e => e.LastError).FullWidth();
        });
    }
}

/// <summary>The instance outbox: only platform staff see it. The body is not shown: it can hold a sign-in link.</summary>
public sealed class PlatformInstanceEmailOutboxSource(SystemEmailService emails, IAdminCenterAccess access) : TableSource<PlatformInstanceEmailOutboxEntry>
{
    public override bool CanAccess(ICurrentUser user) => access.Scope(user).IsStaff;

    public override async Task<IReadOnlyList<PlatformInstanceEmailOutboxEntry>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => [.. (await emails.OutboxAsync(cancellationToken)).Select(e => new PlatformInstanceEmailOutboxEntry
        {
            EntryNo = e.EntryNo, Status = e.Status, Template = e.QueuedBy, Subject = e.Subject, To = e.To, Attempts = e.Attempts, NextAttemptAt = e.NextAttemptAt,
            LastError = e.LastError, QueuedAt = e.QueuedAt, SentAt = e.SentAt, MessageId = e.MessageId,
            SystemCreatedAt = e.SystemCreatedAt, SystemModifiedAt = e.SystemModifiedAt,
        })];
}
