using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Email;

// Las tablas del correo saliente (03/12/2026, plan «buzones de correo»): los buzones, la bandeja de salida con sus adjuntos y
// la configuración. Todas son del entorno (DataPerCompany = false): un administrador ve todos los correos y la bandeja apunta
// la empresa desde la que se encoló cada uno. Ver docs/correo.md.

/// <summary>Cómo envía un buzón.</summary>
public enum EmailConnector
{
    [Caption("SMTP")] Smtp,
    [Caption("Microsoft Graph")] MicrosoftGraph,
}

/// <summary>El cifrado de la conexión SMTP. El certificado del servidor se valida siempre.</summary>
public enum SmtpSecurity
{
    [Caption("None")] None,
    [Caption("STARTTLS")] StartTls,
    [Caption("SSL/TLS on connect")] SslOnConnect,
}

/// <summary>El estado de un correo de la bandeja.</summary>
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
/// Un buzón de envío del entorno: SMTP (servidor, puerto, cifrado, usuario y contraseña) o Microsoft Graph (una aplicación de
/// Entra ID con el permiso <c>Mail.Send</c>). Las credenciales van cifradas (<c>[Secret]</c>). Uno es el de por defecto: el
/// que usa una extensión que no elige buzón. Deshabilitado, sus correos esperan en la bandeja sin gastar intentos.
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

    /// <summary>El remitente; en Microsoft Graph, además, el buzón desde el que se envía.</summary>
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

    /// <summary>Correos por minuto como mucho, para no pasar los límites del proveedor; 0, sin límite.</summary>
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
/// Un correo de la bandeja de salida: encolado, en envío, enviado, fallido o cancelado. Lo escribe <c>IEmail</c> en la
/// transacción de quien lo pide y lo mueve el envío en segundo plano; desde la interfaz solo se reintenta o se cancela.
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

    /// <summary>Cuándo pasó a <see cref="EmailStatus.Sending"/>: uno que lleva demasiado (el proceso cayó) vuelve a la cola.</summary>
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

    /// <summary>La empresa desde la que se encoló; los eventos de después del envío corren en ella.</summary>
    [MaxLength(30)]
    [Field("company"), Caption("Company")]
    public string? Company { get; set; }

    /// <summary>La tabla del registro del que trata el correo (<c>esquema.tabla</c>).</summary>
    [MaxLength(130)]
    [Field("source_table"), Caption("Source Table")]
    public string? SourceTable { get; set; }

    [Field("source_record"), Caption("Source Record ID")]
    public Guid? SourceRecord { get; set; }

    /// <summary>La clave del registro en texto (<c>No.=C0001</c>), para verla sin abrirlo.</summary>
    [MaxLength(250)]
    [Field("source_key"), Caption("Source Record")]
    public string? SourceKey { get; set; }

    /// <summary>El id que devolvió el servidor al aceptar el correo, para soporte.</summary>
    [MaxLength(250)]
    [Field("message_id"), Caption("Message ID")]
    public string? MessageId { get; set; }

    [Field("attachment_count"), Caption("Attachments")]
    public int AttachmentCount { get; set; }
}

/// <summary>Un adjunto de un correo de la bandeja: un archivo del almacenamiento del entorno. Se borra con su correo.</summary>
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

/// <summary>La configuración del correo del entorno: cuántos intentos y cuántos días se guardan los enviados.</summary>
[Table("email_setup", DataPerCompany = false), Caption("Email Setup")]
public class EmailSetup : SetupTable
{
    /// <summary>Días que se guardan los enviados y cancelados; 0, para siempre. Los fallidos se quedan hasta que alguien los borra o reintenta.</summary>
    [MinValue(0)]
    [Field("retention_days"), Caption("Keep Sent Emails (Days)")]
    public int RetentionDays { get; set; } = EmailDefaults.RetentionDays;

    /// <summary>Intentos antes de dar un correo por fallido, contando el primero.</summary>
    [MinValue(1), MaxValue(20)]
    [Field("max_attempts"), Caption("Max. Attempts")]
    public int MaxAttempts { get; set; } = EmailDefaults.MaxAttempts;
}

public static class EmailDefaults
{
    public const int RetentionDays = 90;
    public const int MaxAttempts = 6;
}
