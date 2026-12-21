using System.Text;
using Microsoft.AspNetCore.Http;

namespace DotFoundry.Runtime.Api;

/// <summary>The response of an <see cref="ApiSubRequest"/>: status, the headers a caller needs and the JSON body (or empty).</summary>
internal sealed record ApiSubResponse(int Status, IReadOnlyDictionary<string, string> Headers, byte[] Body)
{
    public bool Succeeded => Status is >= 200 and < 300;
}

/// <summary>
/// Runs one API request inside another (a <c>$batch</c> operation, an MCP tool call) through
/// <see cref="ApiService.HandleAsync"/>, with the caller's identity and services: permissions, validation, etags and errors
/// are exactly those of the same request sent on its own. It does not pass through the middleware again (rate limiting,
/// authentication) and ignores <c>Idempotency-Key</c>, which belongs to the outer request.
/// </summary>
internal static class ApiSubRequest
{
    public static async Task<ApiSubResponse> SendAsync(ApiService api, HttpContext http, string tenant, string environment,
        string publisher, string group, string version, string method, string resource, string? query = null,
        IEnumerable<KeyValuePair<string, string>>? headers = null, string? body = null, string? path = null)
    {
        var context = new DefaultHttpContext
        {
            RequestServices = http.RequestServices,
            User = http.User,
            RequestAborted = http.RequestAborted,
            Items = { [ApiIdempotency.NestedItem] = true },
        };
        var request = context.Request;
        request.Method = method;
        request.Scheme = http.Request.Scheme;
        request.Host = http.Request.Host;
        request.PathBase = http.Request.PathBase;
        request.Path = path ?? $"/{tenant}/{environment}/api/{publisher}/{group}/{version}/{resource}";
        if (!string.IsNullOrEmpty(query)) request.QueryString = new QueryString(query.StartsWith('?') ? query : "?" + query);
        foreach (var (name, value) in headers ?? [])
            request.Headers[name] = value;
        if (body is not null)
        {
            request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
            if (string.IsNullOrEmpty(request.ContentType)) request.ContentType = "application/json";
        }
        var output = new MemoryStream();
        context.Response.Body = output;
        await api.HandleAsync(context, tenant, environment, publisher, group, version, resource);

        var response = new Dictionary<string, string>(StringComparer.Ordinal);
        if (context.Response.ContentType is { } contentType) response["content-type"] = contentType;
        if (context.Response.Headers.Location.ToString() is { Length: > 0 } location) response["location"] = location;
        if (context.Response.Headers.ETag.ToString() is { Length: > 0 } etag) response["etag"] = etag;
        if (context.Response.Headers.RetryAfter.ToString() is { Length: > 0 } retryAfter) response["retry-after"] = retryAfter;
        var json = context.Response.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) == true;
        return new ApiSubResponse(context.Response.StatusCode, response, json ? output.ToArray() : []);
    }
}
