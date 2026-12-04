using System.Globalization;
using DotFoundry.Events;
using DotFoundry.Tables;

namespace DotFoundry.Email;

// Correo saliente (03/12/2026, plan «buzones de correo»): los buzones son una tabla del entorno que mantiene el
// administrador (SMTP o Microsoft Graph, con las credenciales cifradas) y la bandeja de salida los envía en segundo plano con
// reintentos. Una extensión solo ve estas piezas: elegir buzón en su configuración y encolar correos. Ver docs/correo.md.

/// <summary>
/// El campo guarda el código de un buzón de correo del entorno (el «Notification Email Account» de una tabla de
/// configuración): en la ficha se elige de la lista de buzones, con su validación y sin dejar borrar un buzón que se usa, como
/// una relación con la tabla de buzones de la plataforma (que una extensión no puede nombrar con <c>[TableRelation]</c>). Solo
/// en un campo de texto; en otro, el error <c>DF0240</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = true, AllowMultiple = false)]
public sealed class EmailAccountCodeAttribute : Attribute;

/// <summary>Un correo para encolar con <see cref="IEmail.EnqueueAsync"/>.</summary>
public sealed class EmailMessage
{
    /// <summary>Destinatarios; cada elemento puede llevar varias direcciones separadas por <c>;</c>.</summary>
    public IReadOnlyList<string> To { get; init; } = [];

    public IReadOnlyList<string> Cc { get; init; } = [];

    public IReadOnlyList<string> Bcc { get; init; } = [];

    /// <summary>A quién contestan los destinatarios; sin él, al remitente del buzón.</summary>
    public string? ReplyTo { get; init; }

    public string Subject { get; init; } = string.Empty;

    /// <summary>El cuerpo, en texto o en HTML (<see cref="IsHtml"/>). El HTML se sanea al encolar: sin scripts ni eventos.</summary>
    public string Body { get; init; } = string.Empty;

    public bool IsHtml { get; init; }

    public IReadOnlyList<EmailAttachment> Attachments { get; init; } = [];

    /// <summary>El registro del que trata el correo: la bandeja lo enseña, lo abre con «Show record» y lo pasa a los eventos.</summary>
    public TableEntity? Source { get; init; }
}

/// <summary>Un adjunto: un archivo ya guardado en el entorno o un contenido que se guarda al encolar.</summary>
public sealed class EmailAttachment
{
    private EmailAttachment() { }

    /// <summary>El id de un archivo del entorno (<c>IFileStorage</c>, un campo <c>[Media]</c> o un adjunto de un registro); se copia al encolar.</summary>
    public Guid? FileId { get; private init; }

    /// <summary>El contenido, para un archivo que no está guardado; se lee entero al encolar.</summary>
    public Stream? Content { get; private init; }

    /// <summary>El nombre que ve el destinatario; con un <see cref="FileId"/>, sin él, el del archivo.</summary>
    public string? FileName { get; private init; }

    /// <summary>El tipo de contenido; sin él, el del archivo o el que corresponde a la extensión del nombre.</summary>
    public string? ContentType { get; private init; }

    /// <summary>Para una imagen en línea en un cuerpo HTML (<c>&lt;img src="cid:logo"&gt;</c>).</summary>
    public string? ContentId { get; private init; }

    public static EmailAttachment FromFile(Guid fileId, string? fileName = null, string? contentId = null)
        => new() { FileId = fileId, FileName = fileName, ContentId = contentId };

    public static EmailAttachment FromStream(Stream content, string fileName, string? contentType = null, string? contentId = null)
        => new() { Content = content ?? throw new ArgumentNullException(nameof(content)), FileName = fileName, ContentType = contentType, ContentId = contentId };

    public static EmailAttachment FromBytes(byte[] content, string fileName, string? contentType = null, string? contentId = null)
        => FromStream(new MemoryStream(content ?? throw new ArgumentNullException(nameof(content)), writable: false), fileName, contentType, contentId);
}

/// <summary>
/// El correo saliente del entorno. Se recibe por inyección en acciones, suscriptores y jobs. Un correo encolado es una fila
/// de la bandeja de salida escrita <b>en la transacción de quien lo pide</b>: si la acción falla y se revierte, el correo no
/// sale. La plataforma lo envía después, en segundo plano y con reintentos.
/// </summary>
public interface IEmail
{
    /// <summary>
    /// Encola un correo en el buzón <paramref name="account"/> (el código de un campo <see cref="EmailAccountCodeAttribute"/>;
    /// null, el buzón por defecto del entorno) y devuelve su número en la bandeja. Lanza <see cref="PlatformException"/> sin
    /// buzón (<c>DF0241</c>), con un buzón que no existe o está deshabilitado (<c>DF0242</c>), con direcciones mal formadas o
    /// sin destinatarios (<c>DF0243</c>) y con adjuntos que pasan el límite (<c>DF0244</c>).
    /// </summary>
    Task<int> EnqueueAsync(EmailMessage message, string? account = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// La cultura del usuario de la plataforma con ese código (su idioma y región de «My settings»), para escribir el correo
    /// en su idioma con <c>using (Translations.Use(cultura)) { … T(…) … }</c>. Sin usuario o sin idioma, la del entorno (inglés).
    /// </summary>
    Task<CultureInfo> CultureOfAsync(string userCode, CancellationToken cancellationToken = default);
}

/// <summary>
/// Un correo de la bandeja se envió (evento de integración de la plataforma; 03/12/2026). Corre en la transacción con la que
/// la bandeja lo marca enviado, como el sistema, en la empresa desde la que se encoló.
/// </summary>
public sealed record OnAfterEmailSent(int EntryNo, string? SourceTable, Guid? SourceRecord) : IIntegrationEvent;

/// <summary>Un correo de la bandeja quedó fallido: un error definitivo o se agotaron los intentos. Como <see cref="OnAfterEmailSent"/>.</summary>
public sealed record OnAfterEmailFailed(int EntryNo, string? SourceTable, Guid? SourceRecord, string Error) : IIntegrationEvent;
