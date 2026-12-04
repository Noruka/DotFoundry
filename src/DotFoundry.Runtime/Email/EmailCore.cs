using Ganss.Xss;
using MimeKit;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Email;

/// <summary>Códigos de error del correo saliente (03/12/2026). <c>DF0240</c> es del compilador de metadatos.</summary>
public static class EmailErrors
{
    /// <summary><c>[EmailAccountCode]</c> en un campo que no es texto (al compilar el modelo).</summary>
    public const string InvalidAccountField = "DF0240";

    /// <summary>Encolar sin buzón: no se indicó y no hay uno por defecto.</summary>
    public const string NoAccount = "DF0241";

    /// <summary>El buzón indicado no existe o está deshabilitado.</summary>
    public const string AccountNotAvailable = "DF0242";

    /// <summary>Una dirección mal formada o un correo sin destinatarios.</summary>
    public const string InvalidAddress = "DF0243";

    /// <summary>Los adjuntos pasan del límite (por defecto 25 MB en total).</summary>
    public const string AttachmentsTooLarge = "DF0244";

    /// <summary>El buzón está mal configurado (sin servidor, sin credenciales, sin tenant…) al probarlo o al enviar.</summary>
    public const string AccountMisconfigured = "DF0245";

    /// <summary>No se pudo descifrar una credencial del buzón (claves de Data Protection perdidas o cambiadas).</summary>
    public const string SecretUnreadable = "DF0246";

    /// <summary>El servidor rechazó el correo o no se pudo hablar con él: el error de un envío (temporal o definitivo).</summary>
    public const string SendFailed = "DF0247";
}

/// <summary>Un error del correo con su código; el mensaje lo lleva al final, como los demás códigos de la plataforma.</summary>
public sealed class EmailException(string code, string message) : PlatformException($"{message} ({code})")
{
    public string Code { get; } = code;
}

/// <summary>
/// Lo que pasó al enviar un correo: <see cref="Transient"/> se reintenta (la red, un 4xx de SMTP, un 429 o 5xx de Graph);
/// lo demás (credenciales, dirección rechazada, un 400 de Graph) lo da por fallido.
/// </summary>
public sealed class EmailSendException(string message, bool transient, Exception? inner = null) : Exception(message, inner)
{
    public bool Transient { get; } = transient;
}

/// <summary>Las direcciones de correo: una lista con <c>;</c> o <c>,</c>, cada una con nombre o sin él («Ana &lt;ana@x.com&gt;»).</summary>
public static class EmailAddresses
{
    /// <summary>Las direcciones de los textos, sin repetir; <see cref="EmailException"/> (<c>DF0243</c>) si alguna está mal.</summary>
    public static List<MailboxAddress> Parse(IEnumerable<string?> values)
    {
        var result = new List<MailboxAddress>();
        foreach (var value in values)
        {
            foreach (var part in Split(value))
            {
                if (!MailboxAddress.TryParse(ParserOptions.Default, part, out var address) || !IsValid(address.Address))
                    throw new EmailException(EmailErrors.InvalidAddress, Globalization.Translations.T("'{0}' is not a valid email address.", part));
                if (!result.Any(a => string.Equals(a.Address, address.Address, StringComparison.OrdinalIgnoreCase)))
                    result.Add(address);
            }
        }
        return result;
    }

    /// <summary>Una dirección sola (<c>ana@x.com</c>): una arroba, algo antes y un dominio con punto, sin espacios ni controles.</summary>
    public static bool IsValid(string? address)
    {
        if (string.IsNullOrWhiteSpace(address) || address.Length > 254) return false;
        var at = address.LastIndexOf('@');
        if (at <= 0 || at == address.Length - 1 || address.IndexOf('@') != at) return false;
        var domain = address[(at + 1)..];
        return !address.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>' or ',' or ';' or '"')
            && domain.Contains('.') && !domain.StartsWith('.') && !domain.EndsWith('.') && !domain.Contains("..");
    }

    /// <summary>Las direcciones para guardar en la bandeja: <c>a@x.com; Ana &lt;b@y.com&gt;</c>.</summary>
    public static string Join(IEnumerable<MailboxAddress> addresses) => string.Join("; ", addresses.Select(a => a.ToString()));

    private static IEnumerable<string> Split(string? value)
        => (value ?? string.Empty).Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>El HTML de un correo, saneado al encolar: sin scripts, eventos, formularios ni marcos; las imágenes <c>cid:</c> se conservan.</summary>
public static class EmailHtml
{
    private static readonly HtmlSanitizer Sanitizer = Create();

    public static string Sanitize(string html) => Sanitizer.Sanitize(html ?? string.Empty);

    private static HtmlSanitizer Create()
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedSchemes.Add("mailto");
        sanitizer.AllowedSchemes.Add("cid");
        sanitizer.AllowedAttributes.Add("class");
        sanitizer.AllowedTags.Remove("form");
        sanitizer.AllowedTags.Remove("input");
        sanitizer.AllowedTags.Remove("button");
        sanitizer.AllowedTags.Remove("textarea");
        sanitizer.AllowedTags.Remove("select");
        return sanitizer;
    }
}

/// <summary>Las esperas entre intentos: 1, 5, 15, 60 y 240 minutos; desde el sexto, 240.</summary>
public static class EmailRetries
{
    private static readonly int[] Minutes = [1, 5, 15, 60, 240];

    /// <summary>La espera después del intento número <paramref name="attempts"/> (1 = el primero falló).</summary>
    public static TimeSpan Delay(int attempts) => TimeSpan.FromMinutes(Minutes[Math.Clamp(attempts, 1, Minutes.Length) - 1]);
}
