using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Email;

// Outgoing email tables: email accounts, the outbox with its attachments, and the setup. All belong to the environment
// (DataPerCompany = false): an administrator sees every email and the outbox records the company each one was queued from.
// See docs/correo.md.

/// <summary>How an email account sends.</summary>
public enum EmailConnector
{
    [Caption("SMTP")] Smtp,
    [Caption("Microsoft Graph")] MicrosoftGraph,
}

/// <summary>SMTP connection encryption. The server certificate is always validated.</summary>
public enum SmtpSecurity
{
    [Caption("None")] None,
    [Caption("STARTTLS")] StartTls,
    [Caption("SSL/TLS on connect")] SslOnConnect,
}

/// <summary>The status of an outbox email.</summary>
public enum EmailStatus
{
    [Style(FieldStyle.StandardAccent)] Queued,
    [Style(FieldStyle.Ambiguous)] Sending,
    [Style(FieldStyle.Favorable)] Sent,
    [Style(FieldStyle.Unfavorable)] Failed,
    [Style(FieldStyle.Subordinate)] Cancelled,
}

public enum EmailBodyFormat
{
    Text,
    [Caption("HTML")] Html,
}

/// <summary>
/// An environment email account: SMTP (server, port, encryption, user name and password) or Microsoft Graph (an Entra ID
/// application with the <c>Mail.Send</c> permission). Credentials are encrypted (<c>[Secret]</c>). One is the default: the
/// one used by an extension that does not choose an account. When disabled, its emails wait in the outbox without spending
/// attempts.
/// </summary>
[Table("email_account", DataPerCompany = false), Caption("Email Account")]
public class EmailAccount : TableEntity
{
    [Key, MaxLength(20), NotBlank]
    [Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [Field("connector"), Caption("Connector")]
    public EmailConnector Connector { get; set; }

    /// <summary>The sender; with Microsoft Graph, also the mailbox it sends from.</summary>
    [MaxLength(250)]
    [Field("from_address"), Caption("From Address")]
    public string FromAddress { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("from_name"), Caption("From Name")]
    public string? FromName { get; set; }

    [Field("is_default"), Caption("Default")]
    public bool IsDefault { get; set; }

    [Field("enabled"), Caption("Enabled")]
    public bool Enabled { get; set; } = true;

    [MaxLength(250)]
    [Field("smtp_host"), Caption("Server")]
    public string? SmtpHost { get; set; }

    [MinValue(0), MaxValue(65535)]
    [Field("smtp_port"), Caption("Port")]
    public int SmtpPort { get; set; } = 587;

    [Field("smtp_security"), Caption("Security")]
    public SmtpSecurity SmtpSecurity { get; set; } = SmtpSecurity.StartTls;

    [MaxLength(250)]
    [Field("smtp_user_name"), Caption("User Name")]
    public string? SmtpUserName { get; set; }

    [Secret, MaxLength(250)]
    [Field("smtp_password"), Caption("Password")]
    public string? SmtpPassword { get; set; }

    [MaxLength(100)]
    [Field("tenant_id"), Caption("Tenant ID")]
    public string? TenantId { get; set; }

    [MaxLength(100)]
    [Field("client_id"), Caption("Client ID")]
    public string? ClientId { get; set; }

    [Secret, MaxLength(250)]
    [Field("client_secret"), Caption("Client Secret")]
    public string? ClientSecret { get; set; }

    [Field("save_to_sent_items"), Caption("Save to Sent Items")]
    public bool SaveToSentItems { get; set; } = true;

    /// <summary>Maximum emails per minute, to stay within the provider's limits; 0 means no limit.</summary>
    [MinValue(0)]
    [Field("max_per_minute"), Caption("Max. Emails per Minute")]
    public int MaxPerMinute { get; set; }

    [Field("last_test_at"), Caption("Last Test At")]
    public DateTimeOffset? LastTestAt { get; set; }

    [MaxLength(2048)]
    [Field("last_test_result"), Caption("Last Test Result")]
    public string? LastTestResult { get; set; }

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(FromAddress) && FromAddress.Length > 0 && !EmailAddresses.IsValid(FromAddress))
            throw new FieldValidationException(fieldName, T("'{0}' is not a valid email address.", FromAddress));
    }
}

/// <summary>
/// An outbox email: queued, sending, sent, failed or canceled. <c>IEmail</c> writes it in the requester's transaction and
/// the background sender moves it along; from the UI it can only be retried or canceled.
/// </summary>
[Table("email_outbox", DataPerCompany = false), Caption("Email Outbox Entry"), NoChangeLog]
[Index(nameof(Status), nameof(NextAttemptAt))]
public class EmailOutboxEntry : TableEntity
{
    [Key, AutoIncrement]
    [Field("entry_no"), Caption("Entry No.")]
    public int EntryNo { get; set; }

    [MaxLength(20)]
    [TableRelation(typeof(EmailAccount), DisplayField = nameof(EmailAccount.Name))]
    [Field("account_code"), Caption("Email Account")]
    public string AccountCode { get; set; } = string.Empty;

    [Field("status"), Caption("Status")]
    public EmailStatus Status { get; set; }

    [MaxLength(2048)]
    [Field("to_addresses"), Caption("To")]
    public string To { get; set; } = string.Empty;

    [MaxLength(2048)]
    [Field("cc_addresses"), Caption("Cc")]
    public string? Cc { get; set; }

    [MaxLength(2048)]
    [Field("bcc_addresses"), Caption("Bcc")]
    public string? Bcc { get; set; }

    [MaxLength(250)]
    [Field("reply_to"), Caption("Reply To")]
    public string? ReplyTo { get; set; }

    [MaxLength(250)]
    [Field("subject"), Caption("Subject")]
    public string Subject { get; set; } = string.Empty;

    [Field("body"), Caption("Body")]
    public string Body { get; set; } = string.Empty;

    [Field("body_format"), Caption("Body Format")]
    public EmailBodyFormat BodyFormat { get; set; }

    [Field("attempts"), Caption("Attempts")]
    public int Attempts { get; set; }

    [Field("next_attempt_at"), Caption("Next Attempt At")]
    public DateTimeOffset? NextAttemptAt { get; set; }

    /// <summary>When it moved to <see cref="EmailStatus.Sending"/>: one stuck there too long (the process crashed) goes back to the queue.</summary>
    [Field("sending_since"), Caption("Sending Since")]
    public DateTimeOffset? SendingSince { get; set; }

    [MaxLength(2048)]
    [Field("last_error"), Caption("Last Error")]
    public string? LastError { get; set; }

    [Field("queued_at"), Caption("Queued At")]
    public DateTimeOffset QueuedAt { get; set; }

    [Field("sent_at"), Caption("Sent At")]
    public DateTimeOffset? SentAt { get; set; }

    [MaxLength(50)]
    [Field("queued_by"), Caption("Queued By")]
    public string? QueuedBy { get; set; }

    /// <summary>The company it was queued from; post-send events run in it.</summary>
    [MaxLength(30)]
    [Field("company"), Caption("Company")]
    public string? Company { get; set; }

    /// <summary>The table of the record the email is about (<c>schema.table</c>).</summary>
    [MaxLength(130)]
    [Field("source_table"), Caption("Source Table")]
    public string? SourceTable { get; set; }

    [Field("source_record"), Caption("Source Record ID")]
    public Guid? SourceRecord { get; set; }

    /// <summary>The record's key as text (<c>No.=C0001</c>), to see it without opening it.</summary>
    [MaxLength(250)]
    [Field("source_key"), Caption("Source Record")]
    public string? SourceKey { get; set; }

    /// <summary>The id the server returned when accepting the email, for support.</summary>
    [MaxLength(250)]
    [Field("message_id"), Caption("Message ID")]
    public string? MessageId { get; set; }

    [Field("attachment_count"), Caption("Attachments")]
    public int AttachmentCount { get; set; }
}

/// <summary>An attachment of an outbox email: a file in the environment's storage. Deleted with its email.</summary>
[Table("email_attachment", DataPerCompany = false), Caption("Email Attachment"), NoChangeLog]
public class EmailOutboxAttachment : TableEntity
{
    [Key]
    [TableRelation(typeof(EmailOutboxEntry), OnDelete = RelationDelete.Cascade)]
    [Field("entry_no"), Caption("Entry No.")]
    public int EntryNo { get; set; }

    [Key]
    [Field("line_no"), Caption("Line No.")]
    public int LineNo { get; set; }

    [Media]
    [Field("file"), Caption("File")]
    public Guid? File { get; set; }

    [MaxLength(250)]
    [Field("file_name"), Caption("File Name")]
    public string FileName { get; set; } = string.Empty;

    [MaxLength(250)]
    [Field("content_type"), Caption("Content Type")]
    public string ContentType { get; set; } = string.Empty;

    [MaxLength(250)]
    [Field("content_id"), Caption("Content ID")]
    public string? ContentId { get; set; }

    [Field("size"), Caption("Size")]
    public long Size { get; set; }
}

/// <summary>The environment's email setup: how many attempts, and how many days sent emails are kept.</summary>
[Table("email_setup", DataPerCompany = false), Caption("Email Setup")]
public class EmailSetup : SetupTable
{
    /// <summary>Days sent and canceled emails are kept; 0 means forever. Failed ones stay until someone deletes or retries them.</summary>
    [MinValue(0)]
    [Field("retention_days"), Caption("Keep Sent Emails (Days)")]
    public int RetentionDays { get; set; } = EmailDefaults.RetentionDays;

    /// <summary>Attempts before an email is marked as failed, counting the first one.</summary>
    [MinValue(1), MaxValue(20)]
    [Field("max_attempts"), Caption("Max. Attempts")]
    public int MaxAttempts { get; set; } = EmailDefaults.MaxAttempts;
}

public static class EmailDefaults
{
    public const int RetentionDays = 90;
    public const int MaxAttempts = 6;
}
