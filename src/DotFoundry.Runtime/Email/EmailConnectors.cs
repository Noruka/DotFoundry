using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Email;

/// <summary>An email ready to send: validated addresses, sanitized body and attachments opened at send time.</summary>
public sealed record OutgoingEmail(
    MailboxAddress From,
    IReadOnlyList<MailboxAddress> To,
    IReadOnlyList<MailboxAddress> Cc,
    IReadOnlyList<MailboxAddress> Bcc,
    MailboxAddress? ReplyTo,
    string Subject,
    string Body,
    bool IsHtml,
    IReadOnlyList<OutgoingAttachment> Attachments);

public sealed record OutgoingAttachment(string FileName, string ContentType, string? ContentId, long Size, Func<CancellationToken, Task<Stream>> OpenAsync);

/// <summary>
/// Sends through one email account type (<see cref="EmailConnector"/>). Connectors belong to the platform: extensions
/// neither see them nor add others. They return the message id given by the server, if any, and throw
/// <see cref="EmailSendException"/> with the classified failure or <see cref="EmailException"/> (<c>DF0245</c>) if the
/// account is missing something.
/// </summary>
public interface IEmailConnector
{
    EmailConnector Kind { get; }

    Task<string?> SendAsync(EmailAccount account, OutgoingEmail email, CancellationToken cancellationToken);
}

/// <summary>Outgoing email options (<c>DotFoundry:Email</c>).</summary>
public sealed class EmailOptions
{
    public const string Section = "DotFoundry:Email";
    public const string GraphHttpClient = "dotfoundry-email-graph";

    /// <summary>How often the background sender checks the outbox (besides when a new email is committed).</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Maximum total size of an email's attachments.</summary>
    public long MaxAttachmentBytes { get; set; } = 25L * 1024 * 1024;

    /// <summary>Emails taken per pass per environment.</summary>
    public int BatchSize { get; set; } = 50;

    /// <summary>An email that has been sending for longer than this (the process crashed) goes back to the queue.</summary>
    public TimeSpan StuckAfter { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Timeout for the SMTP connection or each Graph call.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The Entra ID sign-in authority (another cloud, or a test server).</summary>
    public Uri GraphLogin { get; set; } = new("https://login.microsoftonline.com/");

    public Uri GraphApi { get; set; } = new("https://graph.microsoft.com/v1.0/");
}

/// <summary>SMTP with MailKit: <c>STARTTLS</c> or TLS on connect, server certificate always validated, user name and password.</summary>
public sealed class SmtpEmailConnector(EmailOptions options) : IEmailConnector
{
    public EmailConnector Kind => EmailConnector.Smtp;

    public async Task<string?> SendAsync(EmailAccount account, OutgoingEmail email, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(account.SmtpHost) || account.SmtpPort <= 0)
            throw new EmailException(EmailErrors.AccountMisconfigured, T("The email account {0} has no SMTP server or port.", account.Code));
        using var message = await BuildAsync(email, cancellationToken);
        using var client = new SmtpClient { Timeout = (int)options.Timeout.TotalMilliseconds };
        try
        {
            var security = account.SmtpSecurity switch
            {
                SmtpSecurity.SslOnConnect => SecureSocketOptions.SslOnConnect,
                SmtpSecurity.StartTls => SecureSocketOptions.StartTls,
                _ => SecureSocketOptions.None,
            };
            await client.ConnectAsync(account.SmtpHost, account.SmtpPort, security, cancellationToken);
            if (!string.IsNullOrEmpty(account.SmtpUserName))
                await client.AuthenticateAsync(account.SmtpUserName, account.SmtpPassword ?? string.Empty, cancellationToken);
            await client.SendAsync(message, cancellationToken);
            await client.DisconnectAsync(quit: true, cancellationToken);
            return message.MessageId;
        }
        catch (Exception ex) when (Classify(ex) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>The MIME message: text or HTML and the attachments (those with a Content-ID, inline).</summary>
    public static async Task<MimeMessage> BuildAsync(OutgoingEmail email, CancellationToken cancellationToken)
    {
        var message = new MimeMessage();
        message.From.Add(email.From);
        message.To.AddRange(email.To);
        message.Cc.AddRange(email.Cc);
        message.Bcc.AddRange(email.Bcc);
        if (email.ReplyTo is not null) message.ReplyTo.Add(email.ReplyTo);
        message.Subject = email.Subject;
        message.MessageId = MimeKit.Utils.MimeUtils.GenerateMessageId(email.From.Domain);
        var body = new BodyBuilder();
        if (email.IsHtml) body.HtmlBody = email.Body;
        else body.TextBody = email.Body;
        foreach (var attachment in email.Attachments)
        {
            var content = new MemoryStream();
            await using (var stream = await attachment.OpenAsync(cancellationToken))
                await stream.CopyToAsync(content, cancellationToken);
            content.Position = 0;
            var type = ContentType.TryParse(attachment.ContentType, out var parsed) ? parsed : new ContentType("application", "octet-stream");
            var part = attachment.ContentId is { Length: > 0 } && email.IsHtml
                ? body.LinkedResources.Add(attachment.FileName, content, type, cancellationToken)
                : body.Attachments.Add(attachment.FileName, content, type, cancellationToken);
            if (attachment.ContentId is { Length: > 0 } id) part.ContentId = id;
        }
        message.Body = body.ToMessageBody();
        return message;
    }

    /// <summary>
    /// Transient: network, server disconnect or 4xx reply. Permanent: credentials, certificate, 5xx (rejected address),
    /// a server that requires authentication (530) and an internationalized address the server cannot take.
    /// </summary>
    public static EmailSendException? Classify(Exception ex) => ex switch
    {
        SmtpCommandException command => new EmailSendException(
            T("The SMTP server answered {0}: {1}", (int)command.StatusCode, command.Message.Trim()), transient: (int)command.StatusCode is >= 400 and < 500, command),
        ServiceNotAuthenticatedException notAuthenticated => new EmailSendException(
            T("The SMTP server requires authentication: {0}", notAuthenticated.Message.Trim()), transient: false, notAuthenticated),
        SmtpUtf8AddressException address => new EmailSendException(
            T("The address {0} is not a valid internationalized email address: {1}", address.Mailbox, address.Message), transient: false, address),
        MailKit.Security.AuthenticationException auth => new EmailSendException(T("The SMTP server rejected the user name or password: {0}", auth.Message), transient: false, auth),
        SslHandshakeException or System.Security.Authentication.AuthenticationException => new EmailSendException(T("The TLS connection with the SMTP server failed (its certificate is not valid for this server, or it does not speak TLS on that port): {0}", ex.Message), transient: false, ex),
        NotSupportedException notSupported => new EmailSendException(T("The SMTP server does not support what the account needs: {0}", notSupported.Message), transient: false, notSupported),
        SmtpProtocolException or ServiceNotConnectedException or IOException or SocketException or TimeoutException or OperationCanceledException
            => new EmailSendException(T("Could not talk to the SMTP server: {0}", ex.Message), transient: true, ex),
        _ => null,
    };
}

/// <summary>
/// Microsoft Graph with application credentials (<c>client_credentials</c> against Entra ID) and <c>HttpClient</c>, without
/// the Graph SDK: <c>POST /users/{sender}/sendMail</c>. With attachments over 3 MB, it creates a draft, uploads the large
/// ones with an upload session and sends it. The token is cached until one minute before it expires.
/// </summary>
public sealed class GraphEmailConnector(IHttpClientFactory clients, EmailOptions options, TimeProvider time) : IEmailConnector
{
    /// <summary>Attachments up to this size go inside the message; larger ones through an upload session.</summary>
    public const long InlineLimit = 3L * 1024 * 1024;

    /// <summary>Chunk size of each upload session <c>PUT</c> (a multiple of 320 KiB, as Graph requires).</summary>
    public const int ChunkSize = 10 * 320 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Expires)> _tokens = new(StringComparer.Ordinal);

    public EmailConnector Kind => EmailConnector.MicrosoftGraph;

    public async Task<string?> SendAsync(EmailAccount account, OutgoingEmail email, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(account.TenantId) || string.IsNullOrWhiteSpace(account.ClientId) || string.IsNullOrEmpty(account.ClientSecret))
            throw new EmailException(EmailErrors.AccountMisconfigured, T("The email account {0} needs the tenant ID, the client ID and the client secret of its Entra ID application.", account.Code));
        var http = clients.CreateClient(GraphHttpClientName);
        var token = await TokenAsync(http, account, cancellationToken);
        var user = Uri.EscapeDataString(email.From.Address);
        try
        {
            if (email.Attachments.All(a => a.Size <= InlineLimit) && email.Attachments.Sum(a => a.Size) <= InlineLimit)
            {
                var payload = new JsonObject { ["message"] = await MessageAsync(email, email.Attachments, cancellationToken), ["saveToSentItems"] = account.SaveToSentItems };
                await CallAsync(http, HttpMethod.Post, $"users/{user}/sendMail", token, payload, cancellationToken);
                return null;
            }

            // Large: draft, small attachments one by one, large ones through an upload session, then send.
            var small = email.Attachments.Where(a => a.Size <= InlineLimit).ToList();
            var draft = await CallAsync(http, HttpMethod.Post, $"users/{user}/messages", token, await MessageAsync(email, [], cancellationToken), cancellationToken);
            var id = draft?["id"]?.GetValue<string>() ?? throw new EmailSendException(T("Microsoft Graph did not return the draft message."), transient: true);
            var path = $"users/{user}/messages/{Uri.EscapeDataString(id)}";
            foreach (var attachment in small)
                await CallAsync(http, HttpMethod.Post, $"{path}/attachments", token, await AttachmentAsync(attachment, cancellationToken), cancellationToken);
            foreach (var attachment in email.Attachments.Where(a => a.Size > InlineLimit))
                await UploadAsync(http, path, token, attachment, cancellationToken);
            await CallAsync(http, HttpMethod.Post, $"{path}/send", token, null, cancellationToken);
            return id;
        }
        catch (HttpRequestException ex)
        {
            throw new EmailSendException(T("Could not talk to Microsoft Graph: {0}", ex.Message), transient: true, ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EmailSendException(T("Microsoft Graph did not answer in {0} seconds.", options.Timeout.TotalSeconds), transient: true, ex);
        }
    }

    public static string GraphHttpClientName => EmailOptions.GraphHttpClient;

    private async Task<string> TokenAsync(HttpClient http, EmailAccount account, CancellationToken cancellationToken)
    {
        var key = $"{account.TenantId}|{account.ClientId}|{account.ClientSecret!.GetHashCode()}";
        if (_tokens.TryGetValue(key, out var cached) && cached.Expires > time.GetUtcNow()) return cached.Token;
        var url = new Uri(options.GraphLogin, $"{Uri.EscapeDataString(account.TenantId!.Trim())}/oauth2/v2.0/token");
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = account.ClientId!.Trim(),
                ["client_secret"] = account.ClientSecret!,
                ["scope"] = options.GraphApi.GetLeftPart(UriPartial.Authority) + "/.default",
            }),
        };
        HttpResponseMessage response;
        try
        {
            response = await SendWithTimeoutAsync(http, request, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new EmailSendException(T("Could not reach the Entra ID sign-in: {0}", ex.Message), transient: true, ex);
        }
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new EmailSendException(T("Entra ID refused the application credentials ({0}): {1}", (int)response.StatusCode, ErrorText(body)),
                    transient: (int)response.StatusCode is 429 or >= 500);
            var json = JsonNode.Parse(body);
            var token = json?["access_token"]?.GetValue<string>() ?? throw new EmailSendException(T("Entra ID did not return an access token."), transient: true);
            var seconds = json["expires_in"]?.GetValue<int>() ?? 3600;
            _tokens[key] = (token, time.GetUtcNow().AddSeconds(Math.Max(0, seconds - 60)));
            return token;
        }
    }

    private async Task<JsonNode?> CallAsync(HttpClient http, HttpMethod method, string path, string token, JsonNode? payload, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, new Uri(options.GraphApi, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (payload is not null) request.Content = JsonContent.Create(payload, options: Json);
        else if (method == HttpMethod.Post) request.Content = new StringContent(string.Empty);
        using var response = await SendWithTimeoutAsync(http, request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new EmailSendException(T("Microsoft Graph answered {0}: {1}", (int)response.StatusCode, ErrorText(body)),
                transient: response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout || (int)response.StatusCode >= 500);
        return body.Length == 0 ? null : JsonNode.Parse(body);
    }

    private async Task UploadAsync(HttpClient http, string message, string token, OutgoingAttachment attachment, CancellationToken cancellationToken)
    {
        var item = new JsonObject
        {
            ["attachmentType"] = "file",
            ["name"] = attachment.FileName,
            ["size"] = attachment.Size,
            ["contentType"] = attachment.ContentType,
        };
        if (attachment.ContentId is { Length: > 0 } id) { item["isInline"] = true; item["contentId"] = id; }
        var session = await CallAsync(http, HttpMethod.Post, $"{message}/attachments/createUploadSession", token, new JsonObject { ["AttachmentItem"] = item }, cancellationToken);
        var uploadUrl = session?["uploadUrl"]?.GetValue<string>() ?? throw new EmailSendException(T("Microsoft Graph did not return an upload session."), transient: true);
        await using var stream = await attachment.OpenAsync(cancellationToken);
        var buffer = new byte[ChunkSize];
        long offset = 0;
        while (offset < attachment.Size)
        {
            var read = 0;
            while (read < buffer.Length && offset + read < attachment.Size)
            {
                var n = await stream.ReadAsync(buffer.AsMemory(read, (int)Math.Min(buffer.Length - read, attachment.Size - offset - read)), cancellationToken);
                if (n == 0) break;
                read += n;
            }
            if (read == 0) throw new EmailSendException(T("The attachment {0} is shorter than its recorded size.", attachment.FileName), transient: false);
            // The upload session URL is already authorized: it must not carry the token.
            using var request = new HttpRequestMessage(HttpMethod.Put, uploadUrl) { Content = new ByteArrayContent(buffer, 0, read) };
            request.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, offset + read - 1, attachment.Size);
            using var response = await SendWithTimeoutAsync(http, request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new EmailSendException(T("Microsoft Graph answered {0} while uploading {1}: {2}", (int)response.StatusCode, attachment.FileName, ErrorText(await response.Content.ReadAsStringAsync(cancellationToken))),
                    transient: response.StatusCode is HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500);
            offset += read;
        }
    }

    private async Task<HttpResponseMessage> SendWithTimeoutAsync(HttpClient http, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.Timeout);
        return await http.SendAsync(request, timeout.Token);
    }

    private static async Task<JsonObject> MessageAsync(OutgoingEmail email, IReadOnlyList<OutgoingAttachment> attachments, CancellationToken cancellationToken)
    {
        var message = new JsonObject
        {
            ["subject"] = email.Subject,
            ["body"] = new JsonObject { ["contentType"] = email.IsHtml ? "HTML" : "Text", ["content"] = email.Body },
            ["from"] = Recipient(email.From),
            ["toRecipients"] = Recipients(email.To),
            ["ccRecipients"] = Recipients(email.Cc),
            ["bccRecipients"] = Recipients(email.Bcc),
        };
        if (email.ReplyTo is not null) message["replyTo"] = Recipients([email.ReplyTo]);
        if (attachments.Count > 0)
        {
            var list = new JsonArray();
            foreach (var attachment in attachments) list.Add(await AttachmentAsync(attachment, cancellationToken));
            message["attachments"] = list;
        }
        return message;
    }

    private static async Task<JsonObject> AttachmentAsync(OutgoingAttachment attachment, CancellationToken cancellationToken)
    {
        using var content = new MemoryStream();
        await using (var stream = await attachment.OpenAsync(cancellationToken))
            await stream.CopyToAsync(content, cancellationToken);
        var item = new JsonObject
        {
            ["@odata.type"] = "#microsoft.graph.fileAttachment",
            ["name"] = attachment.FileName,
            ["contentType"] = attachment.ContentType,
            ["contentBytes"] = Convert.ToBase64String(content.GetBuffer(), 0, (int)content.Length),
        };
        if (attachment.ContentId is { Length: > 0 } id) { item["isInline"] = true; item["contentId"] = id; }
        return item;
    }

    private static JsonArray Recipients(IEnumerable<MailboxAddress> addresses) => [.. addresses.Select(a => (JsonNode)Recipient(a))];

    private static JsonObject Recipient(MailboxAddress address)
    {
        var email = new JsonObject { ["address"] = address.Address };
        if (!string.IsNullOrEmpty(address.Name)) email["name"] = address.Name;
        return new JsonObject { ["emailAddress"] = email };
    }

    /// <summary>The error message of a Graph or Entra ID response, or the beginning of the body.</summary>
    private static string ErrorText(string body)
    {
        try
        {
            var json = JsonNode.Parse(body);
            if (json?["error"] is JsonObject error && error["message"]?.GetValue<string>() is { } message) return message;
            if (json?["error_description"]?.GetValue<string>() is { } description) return description.Split('\n')[0].Trim();
        }
        catch (JsonException)
        {
        }
        return body.Length > 300 ? body[..300] : body;
    }
}
