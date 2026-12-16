# Outgoing email

**English** · [Español](es/email.md)

The platform sends email from **environment mailboxes** (SMTP or Microsoft Graph, with encrypted credentials) through an
**outbox** that sends in the background with retries. Each extension chooses the mailbox in its own setup and enqueues
emails from actions, subscribers and jobs (2026-12-03, "email mailboxes" plan of the base system review). There is no
incoming email, no templates with a designer and no mass mailing.

## For environment administrators

The pages are in Ctrl+K (*Administration* category):

| Page | Purpose |
| --- | --- |
| *Email Accounts* / *Email Account* | The mailboxes: code, name, connector, sender, whether it is enabled and the maximum emails per minute. *SMTP* or *Microsoft Graph* groups depending on the connector. "Send test email" and "Set as default" actions. |
| *Email Outbox* / *Email Outbox Entry* | The outbox: status, recipients, subject, attempts, last error, company and source record. *Pending*, *Failed* and *Sent* views. "Retry", "Cancel" and "Show record" actions; the card shows the body and the attachments. |
| *Email Setup* | Maximum attempts (6) and days sent emails are kept (90). |

The administrator home page (*Platform Administrator*) has the **Failed emails** cue, which opens the outbox.

- **Default mailbox.** Only one; it is the one used when an extension does not choose. "Set as default" changes it.
- **Disabled.** A disabled mailbox does not send: its emails wait in the outbox without using up attempts, and enqueuing a
  new one on it gives `DF0242`.
- **Test.** "Send test email" sends an email right away, without going through the outbox, to the current user (to their
  user address) and stores the date and the result in *Last Test*.
- **Credentials.** The SMTP password and the Graph client secret are `[Secret]` fields: they are encrypted in the database,
  the card does not show them and they are changed by typing a new one ([secret fields](data.md#secret-fields)). If the
  Data Protection keys are lost they must be typed again (`DF0246`).

### SMTP

Server, port, security (`None`, `STARTTLS` or `SSL/TLS on connect`), user and password. The server certificate is always
validated; there is no option to skip it. Without a user there is no authentication (an internal relay). Sending uses
MailKit.

### Microsoft Graph

For a Microsoft 365 mailbox without SMTP: the platform requests a token with the credentials of an Entra ID application
(`client_credentials`) and calls `POST /users/{From Address}/sendMail`. Step by step:

1. In the Entra ID portal, *App registrations* → *New registration* (single tenant, no redirect URI).
2. *API permissions* → *Add a permission* → *Microsoft Graph* → *Application permissions* → `Mail.Send`, and *Grant admin
   consent*.
3. *Certificates & secrets* → *New client secret*. Copy the value (it is shown only once).
4. On the mailbox card: *Microsoft Graph* connector, *From Address* = the sending mailbox, *Tenant ID* (directory ID),
   *Client ID* (application ID) and *Client Secret*.
5. **Restrict the application to the mailboxes it must use**: application `Mail.Send` can send as any mailbox in the
   tenant. In Exchange Online, with PowerShell: `New-ApplicationAccessPolicy -AppId <client id> -PolicyScopeGroupId
   <group with the allowed mailboxes> -AccessRight RestrictAccess` (or Exchange RBAC for Applications).

*Save to Sent Items* saves a copy in the mailbox's *Sent Items*. An email with more than 3 MB of attachments is sent as a
draft: large attachments are uploaded through an **upload session** (3.2 MB chunks) and then it is sent; that path
always leaves the copy in *Sent Items*. Client secret only; certificates are left for later.

### Outbox and retries

1. An email enters as **Queued** with its send time set to now.
2. Background sending checks the outbox every minute (`DotFoundry:Email:Interval`) and as soon as a new email is
   committed. It takes the due ones with `FOR UPDATE SKIP LOCKED` and moves them to **Sending** (two host instances do not
   send the same one), without exceeding each mailbox's maximum per minute.
3. Sent: **Sent**, with the date and the message ID returned by the server.
4. Temporary failure (the network, an SMTP 4xx, a Graph 429 or 5xx): back to **Queued**, waiting 1, 5, 15, 60 and 240
   minutes depending on the attempt; when it reaches the attempts in *Email Setup* it becomes **Failed**.
5. Permanent failure (credentials, certificate, rejected address, an SMTP server that requires authentication or TLS
   the account does not use, an internationalized address the server cannot take, a Graph 400): **Failed** immediately.
6. A **Sending** older than 10 minutes (the process crashed) goes back to the queue. In the worst case the email goes out
   twice: that is better than losing it.

"Retry" puts failed and canceled emails back in the queue with attempts reset to zero; "Cancel" removes queued ones from
the queue. Every night, sent and canceled emails older than the days in *Email Setup* are deleted with their attachments
(failed ones stay); the files are collected by the daily storage cleanup.

### Host options

Section `DotFoundry:Email` (variables `DotFoundry__Email__…`), all with a default value:

| Option | Default | Purpose |
| --- | --- | --- |
| `Interval` | `00:01:00` | How often it checks the outbox (in addition to when an email is committed) |
| `MaxAttachmentBytes` | 25 MB | The maximum total size of an email's attachments (`DF0244`) |
| `BatchSize` | 50 | Emails per pass and environment |
| `StuckAfter` | `00:10:00` | When an email being sent goes back to the queue |
| `Timeout` | `00:01:00` | Timeout of the SMTP connection and of each Graph call |
| `GraphLogin`, `GraphApi` | Microsoft public cloud | Another Microsoft cloud |

## For extension developers

An extension references only the SDK: it gets `[EmailAccountCode]` and `IEmail` in the `DotFoundry.Email` namespace.

**Choose the mailbox in the setup.** A text field with `[EmailAccountCode]` in a `SetupTable` (or in any table) is a
relation to the environment mailboxes: on the card it is picked from the list, it is validated and a mailbox in use cannot
be deleted. On another field type it is `DF0240`.

```csharp
using DotFoundry.Email;

[Table("approval_setup"), Caption("Approval Setup")]
public class ApprovalSetup : SetupTable
{
    [MaxLength(20), EmailAccountCode]
    [Field("notification_account"), Caption("Notification Email Account")]
    public string? NotificationAccount { get; set; }
}
```

**Enqueue.** `IEmail` is received by injection in the extension's actions, subscribers, jobs and services:

```csharp
[PageAction("Send to customer", Icon = Icon.Send)]
public async Task Send(Invoice invoice, IDataContext data, IEmail email, IFileStorage files, CancellationToken cancellationToken)
{
    var setup = await data.SetupAsync<SalesSetup>();
    var culture = await email.CultureOfAsync(invoice.SalespersonCode);   // the recipient's language, if it is a user
    using (Translations.Use(culture))
    {
        await email.EnqueueAsync(new EmailMessage
        {
            To = [invoice.Email],
            Subject = T("Invoice {0}", invoice.No),
            Body = $"<p>{T("Please find attached invoice {0}.", invoice.No)}</p>",
            IsHtml = true,
            Attachments = [EmailAttachment.FromFile(invoice.PdfFile!.Value)],
            Source = invoice,
        }, account: setup.NotificationAccount, cancellationToken);   // null: the default mailbox
    }
}
```

- The email is written **in the transaction of the caller**: if the action fails and is rolled back, it is not sent. It
  returns the email's number in the outbox.
- Recipients in `To`, `Cc` and `Bcc` (each element accepts several addresses separated by `;`) and `ReplyTo`. They are
  checked when enqueuing (`DF0243`).
- The HTML is **sanitized** when enqueuing: no scripts, events (`onclick`), forms or frames. Inline images go as an
  attachment with `contentId` and `<img src="cid:logo">`.
- Attachments: `EmailAttachment.FromFile(id)` (an environment file: a `[Media]` field, a record attachment or something
  stored by `IFileStorage`), `FromStream` or `FromBytes`. They are copied when enqueuing, so deleting the original later
  has no effect.
- `Source` links the email to a record: the outbox shows it, "Show record" opens it and it reaches the events.
- There is no immediate sending: everything goes through the outbox.

**Events.** When an email is sent or fails, the platform publishes `OnAfterEmailSent(EntryNo, SourceTable,
SourceRecord)` or `OnAfterEmailFailed(…, Error)`, as the system and in the company from which it was enqueued. A
subscriber can mark its document; if it throws, the email status is saved anyway.

```csharp
public class InvoiceEmailEvents
{
    [EventSubscriber]
    public void Sent(OnAfterEmailSent e, IDataContext data)
    {
        if (data.Query<Invoice>().FirstOrDefault(i => i.SystemId == e.SourceRecord) is { } invoice)
            invoice.EmailedAt = DateTimeOffset.UtcNow;
    }
}
```

## Permissions

Enqueuing does not require table permissions from the acting user: the outbox belongs to the platform (like number series
or files). For the pages, the system sets are:

- `EMAIL-VIEW`: read the outbox and its attachments, retry and cancel.
- `EMAIL-ADMIN`: in addition, the mailboxes (with their credentials) and *Email Setup*.

## How it works

- **Tables** (system extension, `dotfoundry` schema, all per environment: `DataPerCompany = false`):
  `email_account`, `email_outbox` (with the company in a column), `email_attachment` (cascade-deleted with its email;
  the file is a storage `[Media]` field) and `email_setup`.
- **SDK**: `DotFoundry.Sdk/Email/Email.cs`. `IEmail` is provided by `ExtensionExecution` (also the extension's service
  container) as `Runtime/Email/EmailService` over the current unit of work; on commit it wakes up the sending.
- **Sending**: `Runtime/Email/EmailDispatcher` (background service, like webhooks; in tests it is called by hand with
  `RunOnceAsync` or `RunAsync(environment)`), connectors `SmtpEmailConnector` (MailKit) and `GraphEmailConnector` (named
  `HttpClient` `dotfoundry-email-graph`). The cleanup is the recurring job `dotfoundry:email-retention` (Hangfire, 2:00 UTC).
- **Metadata**: `[EmailAccountCode]` is compiled as a relation to `dotfoundry.email_account` (`MetadataCompiler`,
  alongside `[NoSeriesCode]`).

## Errors

`DF0240`–`DF0247`, in [Error codes](errors.md#outgoing-email-df0240df0249).
