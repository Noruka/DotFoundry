using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Runtime.Security;
using DotFoundry.Security.Endpoints;

namespace DotFoundry.Security.Services;

/// <summary>
/// Failed machine credentials per IP address: a client secret at <c>/connect/token</c> or in HTTP Basic (symbol feed), a
/// bearer token (API, MCP, developer token) or a debug session token. Each failure costs a password hash or a database
/// read, and the per-client rate limit only applies once a client is identified, so an address that fails
/// <see cref="MaxFailures"/> times within <see cref="Window"/> gets 429 (<c>DF0631</c>) on every request that carries
/// credentials until the window passes. Kept in process memory, like <see cref="LoginThrottle"/>. Singleton.
/// </summary>
public sealed class CredentialThrottle(TimeProvider time)
{
    public const int MaxFailures = 50;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _failures = new(StringComparer.Ordinal);

    /// <summary>Whether that address can present credentials now.</summary>
    public bool IsAllowed(string? address)
    {
        if (_failures.TryGetValue(Key(address), out var failures))
            lock (failures)
            {
                Trim(failures);
                if (failures.Count == 0)
                    _failures.TryRemove(Key(address), out _);
                return failures.Count < MaxFailures;
            }
        return true;
    }

    /// <summary>Records a rejected credential.</summary>
    public void Failed(string? address)
    {
        var failures = _failures.GetOrAdd(Key(address), _ => new Queue<DateTimeOffset>());
        lock (failures)
        {
            Trim(failures);
            failures.Enqueue(time.GetUtcNow());
        }
    }

    /// <summary>
    /// Whether a request presents machine credentials: the token endpoint, an <c>Authorization</c> header or a debug
    /// session header. Browser sessions (cookies) have their own limit at sign-in.
    /// </summary>
    public static bool CarriesCredentials(HttpRequest request)
        => request.Path.StartsWithSegments(SecurityEndpoints.TokenPath, StringComparison.OrdinalIgnoreCase)
           || request.Headers.ContainsKey("Authorization")
           || request.Headers.ContainsKey(DotFoundry.Runtime.Debugging.DebugSessionService.HeaderName);

    /// <summary>
    /// Whether the response rejected the credentials: 401 anywhere, or 400 from the token endpoint, which answers
    /// <c>invalid_client</c> that way.
    /// </summary>
    public static bool Rejected(HttpContext http)
        => http.Response.StatusCode == StatusCodes.Status401Unauthorized
           || http.Response.StatusCode == StatusCodes.Status400BadRequest
              && http.Request.Path.StartsWithSegments(SecurityEndpoints.TokenPath, StringComparison.OrdinalIgnoreCase);

    private void Trim(Queue<DateTimeOffset> failures)
    {
        var from = time.GetUtcNow() - Window;
        while (failures.Count > 0 && failures.Peek() < from)
            failures.Dequeue();
    }

    private static string Key(string? address) => string.IsNullOrWhiteSpace(address) ? "unknown" : address;
}

public static class CredentialThrottleMiddleware
{
    /// <summary>
    /// Before authentication: refuses requests with credentials from an address that failed too often, and counts the
    /// ones that fail. Rate limiting by client cannot do it, because it runs after authorization has already refused.
    /// </summary>
    public static IApplicationBuilder UseDotFoundryCredentialThrottle(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        // The host's own calls (its sign-in exchanges the code with itself) must never lock it out of its token endpoint.
        if (!CredentialThrottle.CarriesCredentials(http.Request) || http.Connection.RemoteIpAddress is { } local && System.Net.IPAddress.IsLoopback(local))
        {
            await next(http);
            return;
        }
        var throttle = http.RequestServices.GetRequiredService<CredentialThrottle>();
        var address = http.Connection.RemoteIpAddress?.ToString();
        if (!throttle.IsAllowed(address))
        {
            http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            http.Response.Headers.RetryAfter = ((int)CredentialThrottle.Window.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
            await http.Response.WriteAsJsonAsync(new { error = new { code = SecurityHardeningErrors.CredentialAttemptsExceeded,
                message = $"Too many rejected credentials from this address; try again later. ({SecurityHardeningErrors.CredentialAttemptsExceeded})" } });
            return;
        }
        await next(http);
        if (CredentialThrottle.Rejected(http))
        {
            throttle.Failed(address);
            if (!throttle.IsAllowed(address))
                http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(CredentialThrottle))
                    .LogWarning("Credentials rejected {Max} times in {Minutes} minutes from {Address}: refused until the window passes. ({Code})",
                        CredentialThrottle.MaxFailures, CredentialThrottle.Window.TotalMinutes, address, SecurityHardeningErrors.CredentialAttemptsExceeded);
        }
    });
}
