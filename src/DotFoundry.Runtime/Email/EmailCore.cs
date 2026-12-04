using Ganss.Xss;
using MimeKit;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Email;

/// <summary>Outgoing email error codes. <c>DF0240</c> belongs to the metadata compiler.</summary>
public static class EmailErrors
{
    /// <summary><c>[EmailAccountCode]</c> on a field that is not text (when compiling the model).</summary>
    public const string InvalidAccountField = "DF0240";

    /// <summary>Enqueuing without an email account: none was given and there is no default.</summary>
    public const string NoAccount = "DF0241";

    /// <summary>The given email account does not exist or is disabled.</summary>
    public const string AccountNotAvailable = "DF0242";

    /// <summary>A malformed address or an email without recipients.</summary>
    public const string InvalidAddress = "DF0243";

    /// <summary>The attachments exceed the limit (25 MB in total by default).</summary>
    public const string AttachmentsTooLarge = "DF0244";

    /// <summary>The email account is misconfigured (no server, no credentials, no tenant…) when testing or sending.</summary>
    public const string AccountMisconfigured = "DF0245";

    /// <summary>An email account credential could not be decrypted (Data Protection keys lost or changed).</summary>
    public const string SecretUnreadable = "DF0246";

    /// <summary>The server rejected the email or could not be reached: a send error (transient or permanent).</summary>
    public const string SendFailed = "DF0247";
}

/// <summary>An email error with its code; the message ends with it, like the platform's other codes.</summary>
public sealed class EmailException(string code, string message) : PlatformException($"{message} ({code})")
{
    public string Code { get; } = code;
}

/// <summary>
/// What happened when sending an email: <see cref="Transient"/> is retried (network, an SMTP 4xx, a Graph 429 or 5xx);
/// anything else (credentials, rejected address, a Graph 400) marks it as failed.
/// </summary>
public sealed class EmailSendException(string message, bool transient, Exception? inner = null) : Exception(message, inner)
{
    public bool Transient { get; } = transient;
}

/// <summary>Email addresses: a list separated by <c>;</c> or <c>,</c>, each with or without a name ("Ana &lt;ana@x.com&gt;").</summary>
public static class EmailAddresses
{
    /// <summary>The distinct addresses in the texts; <see cref="EmailException"/> (<c>DF0243</c>) if any is malformed.</summary>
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

    /// <summary>A single address (<c>ana@x.com</c>): one at sign, something before it and a domain with a dot, no spaces or control characters.</summary>
    public static bool IsValid(string? address)
    {
        if (string.IsNullOrWhiteSpace(address) || address.Length > 254) return false;
        var at = address.LastIndexOf('@');
        if (at <= 0 || at == address.Length - 1 || address.IndexOf('@') != at) return false;
        var domain = address[(at + 1)..];
        return !address.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>' or ',' or ';' or '"')
            && domain.Contains('.') && !domain.StartsWith('.') && !domain.EndsWith('.') && !domain.Contains("..");
    }

    /// <summary>The addresses as stored in the outbox: <c>a@x.com; Ana &lt;b@y.com&gt;</c>.</summary>
    public static string Join(IEnumerable<MailboxAddress> addresses) => string.Join("; ", addresses.Select(a => a.ToString()));

    private static IEnumerable<string> Split(string? value)
        => (value ?? string.Empty).Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>An email's HTML, sanitized on enqueue: no scripts, events, forms or frames; <c>cid:</c> images are kept.</summary>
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

/// <summary>Delays between attempts: 1, 5, 15, 60 and 240 minutes; 240 from the sixth on.</summary>
public static class EmailRetries
{
    private static readonly int[] Minutes = [1, 5, 15, 60, 240];

    /// <summary>The delay after attempt number <paramref name="attempts"/> (1 = the first one failed).</summary>
    public static TimeSpan Delay(int attempts) => TimeSpan.FromMinutes(Minutes[Math.Clamp(attempts, 1, Minutes.Length) - 1]);
}
