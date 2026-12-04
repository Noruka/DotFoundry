using System.Globalization;
using DotFoundry.Events;
using DotFoundry.Tables;

namespace DotFoundry.Email;

// Outgoing email: mailboxes are an environment table maintained by the administrator (SMTP or Microsoft Graph, with
// encrypted credentials) and the outbox sends through them in the background with retries. An extension only sees these
// pieces: picking a mailbox in its setup and enqueueing emails. See docs/correo.md.

/// <summary>
/// The field stores the code of an environment mailbox (a setup table's notification email account): on the card it is
/// picked from the mailbox list, validated, and a mailbox in use cannot be deleted, just like a relation to the
/// platform's mailbox table (which an extension cannot name with <c>[TableRelation]</c>). Only on a text field;
/// elsewhere, error <c>DF0240</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = true, AllowMultiple = false)]
public sealed class EmailAccountCodeAttribute : Attribute;

/// <summary>An email to enqueue with <see cref="IEmail.EnqueueAsync"/>.</summary>
public sealed class EmailMessage
{
    /// <summary>Recipients; each element can hold several addresses separated by <c>;</c>.</summary>
    public IReadOnlyList<string> To { get; init; } = [];

    public IReadOnlyList<string> Cc { get; init; } = [];

    public IReadOnlyList<string> Bcc { get; init; } = [];

    /// <summary>Who recipients reply to; without it, the mailbox sender.</summary>
    public string? ReplyTo { get; init; }

    public string Subject { get; init; } = string.Empty;

    /// <summary>The body, as text or HTML (<see cref="IsHtml"/>). HTML is sanitized on enqueue: no scripts or event handlers.</summary>
    public string Body { get; init; } = string.Empty;

    public bool IsHtml { get; init; }

    public IReadOnlyList<EmailAttachment> Attachments { get; init; } = [];

    /// <summary>The record the email is about: the outbox shows it, opens it with "Show record" and passes it to the events.</summary>
    public TableEntity? Source { get; init; }
}

/// <summary>An attachment: a file already stored in the environment or content stored on enqueue.</summary>
public sealed class EmailAttachment
{
    private EmailAttachment() { }

    /// <summary>The id of an environment file (<c>IFileStorage</c>, a <c>[Media]</c> field or a record attachment); copied on enqueue.</summary>
    public Guid? FileId { get; private init; }

    /// <summary>The content, for a file that is not stored; read in full on enqueue.</summary>
    public Stream? Content { get; private init; }

    /// <summary>The name the recipient sees; with a <see cref="FileId"/> and no name, the file's name.</summary>
    public string? FileName { get; private init; }

    /// <summary>The content type; without it, the file's or the one matching the name's extension.</summary>
    public string? ContentType { get; private init; }

    /// <summary>For an inline image in an HTML body (<c>&lt;img src="cid:logo"&gt;</c>).</summary>
    public string? ContentId { get; private init; }

    public static EmailAttachment FromFile(Guid fileId, string? fileName = null, string? contentId = null)
        => new() { FileId = fileId, FileName = fileName, ContentId = contentId };

    public static EmailAttachment FromStream(Stream content, string fileName, string? contentType = null, string? contentId = null)
        => new() { Content = content ?? throw new ArgumentNullException(nameof(content)), FileName = fileName, ContentType = contentType, ContentId = contentId };

    public static EmailAttachment FromBytes(byte[] content, string fileName, string? contentType = null, string? contentId = null)
        => FromStream(new MemoryStream(content ?? throw new ArgumentNullException(nameof(content)), writable: false), fileName, contentType, contentId);
}

/// <summary>
/// The environment's outgoing email. Injected into actions, subscribers and jobs. An enqueued email is an outbox row
/// written <b>in the caller's transaction</b>: if the action fails and rolls back, the email is not sent. The platform
/// sends it afterwards, in the background with retries.
/// </summary>
public interface IEmail
{
    /// <summary>
    /// Enqueues an email in the <paramref name="account"/> mailbox (the code from an <see cref="EmailAccountCodeAttribute"/>
    /// field; null means the environment's default mailbox) and returns its outbox number. Throws
    /// <see cref="PlatformException"/> with no mailbox (<c>DF0241</c>), with a mailbox that does not exist or is disabled
    /// (<c>DF0242</c>), with malformed addresses or no recipients (<c>DF0243</c>) and with attachments over the limit (<c>DF0244</c>).
    /// </summary>
    Task<int> EnqueueAsync(EmailMessage message, string? account = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// The culture of the platform user with that code (their language and region from "My settings"), for writing the
    /// email in their language with <c>using (Translations.Use(culture)) { … T(…) … }</c>. Without a user or language, the
    /// environment's (English).
    /// </summary>
    Task<CultureInfo> CultureOfAsync(string userCode, CancellationToken cancellationToken = default);
}

/// <summary>
/// An outbox email was sent (platform integration event). Runs in the transaction in which the outbox marks it sent, as
/// the system user, in the company it was enqueued from.
/// </summary>
public sealed record OnAfterEmailSent(int EntryNo, string? SourceTable, Guid? SourceRecord) : IIntegrationEvent;

/// <summary>An outbox email failed: a permanent error or retries exhausted. Same as <see cref="OnAfterEmailSent"/>.</summary>
public sealed record OnAfterEmailFailed(int EntryNo, string? SourceTable, Guid? SourceRecord, string Error) : IIntegrationEvent;
