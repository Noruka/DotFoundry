using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using DotFoundry.Data;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Api;

/// <summary>
/// A POST the API received with an <c>Idempotency-Key</c> header: who sent it, a hash of the request and, once it
/// succeeded, its response for replay. Kept for <c>DotFoundry:Api:IdempotencyHours</c> (24).
/// </summary>
[Table("api_idempotency_key", DataPerCompany = false), Caption("API Idempotency Key"), NoChangeLog]
[DotFoundry.Tables.Index(nameof(ExpiresAt))]
public class ApiIdempotencyKey : TableEntity
{
    /// <summary>The M2M client's <c>client_id</c> (or the user's id): two clients never share keys.</summary>
    [Key, MaxLength(100), Field("client_id"), Caption("Client Id")]
    public string ClientId { get; set; } = string.Empty;

    [Key, MaxLength(255), Field("idempotency_key"), Caption("Idempotency Key")]
    public string IdempotencyKey { get; set; } = string.Empty;

    /// <summary>SHA-256 of the method, address and body: the same key with another request is rejected.</summary>
    [MaxLength(64), Field("request_hash"), Caption("Request Hash")]
    public string RequestHash { get; set; } = string.Empty;

    /// <summary>False while the request runs (or if the process stopped before its response was kept).</summary>
    [Field("completed"), Caption("Completed")]
    public bool Completed { get; set; }

    [Field("response_status"), Caption("Response Status")]
    public int ResponseStatus { get; set; }

    [MaxLength(250), Field("content_type"), Caption("Content Type")]
    public string? ContentType { get; set; }

    [MaxLength(2048), Field("location"), Caption("Location")]
    public string? Location { get; set; }

    [MaxLength(100), Field("etag"), Caption("ETag")]
    public string? ETag { get; set; }

    [Field("response_body"), Caption("Response Body")]
    public string? ResponseBody { get; set; }

    /// <summary>The response was larger than <see cref="ApiIdempotency.MaxResponseBytes"/> and was not kept.</summary>
    [Field("too_large"), Caption("Too Large")]
    public bool TooLarge { get; set; }

    [Field("created_at"), Caption("Created At")]
    public DateTimeOffset CreatedAt { get; set; }

    [Field("expires_at"), Caption("Expires At")]
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>
/// Idempotent POST requests: a client that sends <c>Idempotency-Key</c> can repeat a request whose answer it did not get
/// (a timeout, a dropped connection) without creating the record or running the action twice. The key is claimed in its
/// own transaction before the request runs, so a second request with the same key waits for nothing and cannot run it
/// again: while the first runs it gets 409; once the first succeeded, its stored response with
/// <c>Idempotent-Replayed: true</c>; with another method, address or body, 422 (<c>DF0532</c>). A request that fails
/// (any status from 400) releases the key, because nothing was saved and the client may retry it.
/// </summary>
public sealed class ApiIdempotency
{
    private readonly IDbContextFactory<PlatformDbContext> factory;
    private readonly TimeProvider time;
    private readonly TimeSpan lifetime;

    internal ApiIdempotency(IDbContextFactory<PlatformDbContext> factory, TimeProvider time, TimeSpan lifetime)
    {
        this.factory = factory;
        this.time = time;
        this.lifetime = lifetime;
    }

    public const string Header = "Idempotency-Key";
    public const string ReplayedHeader = "Idempotent-Replayed";

    /// <summary>Largest response kept for replay; a larger one is answered once and then 409 (<c>DF0533</c>).</summary>
    public const int MaxResponseBytes = 1024 * 1024;

    /// <summary>Set on the requests of a <c>$batch</c>: the batch as a whole is what is idempotent.</summary>
    public const string NestedItem = "dotfoundry:api-nested";

    /// <summary>Runs <paramref name="handle"/> once for the request's key, or answers from what an earlier request with that key did.</summary>
    internal async Task RunAsync(HttpContext http, string key, Func<Task> handle)
    {
        if (key.Length is 0 or > 255 || key.Any(c => c < 0x20 || c > 0x7E))
            throw new ApiService.ApiStatusException(StatusCodes.Status400BadRequest, "BadRequest",
                $"The {Header} header must have between 1 and 255 printable ASCII characters. ({ResilienceErrors.IdempotencyInvalid})");
        var client = Client(http);
        var hash = await HashAsync(http);
        var cancellationToken = http.RequestAborted;

        if (await ClaimAsync(client, key, hash, cancellationToken) is { } earlier)
        {
            await AnswerAsync(http, earlier, hash);
            return;
        }

        var original = http.Response.Body;
        await using var buffer = new MemoryStream();
        http.Response.Body = buffer;
        var kept = false;
        try
        {
            await handle();
            if (http.Response.StatusCode < 400)
            {
                // The work is saved: from here on the key is never released, even if keeping the response fails.
                kept = true;
                await KeepAsync(client, key, http.Response, buffer, CancellationToken.None);
            }
        }
        finally
        {
            http.Response.Body = original;
            if (!kept) await ReleaseAsync(client, key);
        }
        buffer.Position = 0;
        await buffer.CopyToAsync(original, cancellationToken);
    }

    /// <summary>Who the key belongs to: the API client, or the signed-in user.</summary>
    private static string Client(HttpContext http)
        => http.User.FindFirst(ApiService.ClientIdClaim)?.Value
            ?? http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
            ?? http.User.FindFirst("sub")?.Value
            ?? string.Empty;

    private static async Task<string> HashAsync(HttpContext http)
    {
        http.Request.EnableBuffering();
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(Encoding.UTF8.GetBytes($"{http.Request.Method} {http.Request.Path}{http.Request.QueryString}\n"));
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await http.Request.Body.ReadAsync(chunk, http.RequestAborted)) > 0)
            sha.AppendData(chunk, 0, read);
        http.Request.Body.Position = 0;
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>Claims the key in its own transaction; returns the earlier request's row if someone already has it.</summary>
    private async Task<ApiIdempotencyKey?> ClaimAsync(string client, string key, string hash, CancellationToken cancellationToken)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        var now = time.GetUtcNow();
        await context.Set<ApiIdempotencyKey>().Where(k => k.ExpiresAt < now).ExecuteDeleteAsync(cancellationToken);
        context.Add(new ApiIdempotencyKey { ClientId = client, IdempotencyKey = key, RequestHash = hash, CreatedAt = now, ExpiresAt = now + lifetime });
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return null;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            context.ChangeTracker.Clear();
            return await context.Set<ApiIdempotencyKey>().AsNoTracking().FirstOrDefaultAsync(k => k.ClientId == client && k.IdempotencyKey == key, cancellationToken)
                // Released between the insert and the read: the client can send it again.
                ?? throw Conflict();
        }
    }

    private static async Task AnswerAsync(HttpContext http, ApiIdempotencyKey earlier, string hash)
    {
        if (earlier.RequestHash != hash)
            throw new ApiService.ApiStatusException(StatusCodes.Status422UnprocessableEntity, "UnprocessableEntity",
                $"The {Header} was already used with another request (method, address or body). Use a new key for a new request. ({ResilienceErrors.IdempotencyMismatch})");
        if (!earlier.Completed) throw Conflict();
        if (earlier.TooLarge)
            throw new ApiService.ApiStatusException(StatusCodes.Status409Conflict, "Conflict",
                $"The request with this {Header} was done, but its response was too large to keep, so it cannot be repeated. Read the result with GET. ({ResilienceErrors.IdempotencyTooLarge})");
        var response = http.Response;
        response.StatusCode = earlier.ResponseStatus;
        response.Headers[ReplayedHeader] = "true";
        if (earlier.ContentType is not null) response.ContentType = earlier.ContentType;
        if (earlier.Location is not null) response.Headers.Location = earlier.Location;
        if (earlier.ETag is not null) response.Headers.ETag = earlier.ETag;
        if (earlier.ResponseBody is { Length: > 0 } body)
            await response.WriteAsync(body, Encoding.UTF8, http.RequestAborted);
    }

    private static ApiService.ApiStatusException Conflict()
        => new(StatusCodes.Status409Conflict, "Conflict", $"A request with this {Header} is still running, or stopped before its outcome was known. Read the result with GET before sending it again with a new key.");

    private async Task KeepAsync(string client, string key, HttpResponse response, MemoryStream body, CancellationToken cancellationToken)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        var row = await context.Set<ApiIdempotencyKey>().FirstOrDefaultAsync(k => k.ClientId == client && k.IdempotencyKey == key, cancellationToken);
        if (row is null) return;
        row.Completed = true;
        row.ResponseStatus = response.StatusCode;
        row.ContentType = response.ContentType;
        row.Location = response.Headers.Location.ToString() is { Length: > 0 } location ? location : null;
        row.ETag = response.Headers.ETag.ToString() is { Length: > 0 } etag ? etag : null;
        row.TooLarge = body.Length > MaxResponseBytes;
        row.ResponseBody = row.TooLarge ? null : Encoding.UTF8.GetString(body.GetBuffer(), 0, (int)body.Length);
        await context.SaveChangesAsync(cancellationToken);
    }

    private async Task ReleaseAsync(string client, string key)
    {
        await using var context = await factory.CreateDbContextAsync(CancellationToken.None);
        // Also when the call failed because its session was closed: the client may send it again.
        context.SessionClosed = CancellationToken.None;
        await context.Set<ApiIdempotencyKey>().Where(k => k.ClientId == client && k.IdempotencyKey == key && !k.Completed).ExecuteDeleteAsync(CancellationToken.None);
    }
}
