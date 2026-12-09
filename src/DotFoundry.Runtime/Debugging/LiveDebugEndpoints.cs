using System.Security.Cryptography;
using System.Text;
using DotFoundry.ControlPlane;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DotFoundry.Runtime.Debugging;

/// <summary>
/// Where a debugger attaches to a live sandbox debug session: a WebSocket at
/// <c>/{tenant}/{environment}/_debug/{session}</c>. The request carries the session's token in the
/// <see cref="DebugSessionService.HeaderName"/> header, which only the session's owner can see; no other sign-in is asked
/// for, so a command-line debugger can connect. Wrong environment, unknown or closed session, wrong token or a debugger
/// already attached are refused with <c>DF0452</c>; a session outside a sandbox with <c>DF0450</c>.
/// </summary>
public static class LiveDebugEndpoints
{
    public const string Segment = "_debug";
    public const string Pattern = "/{tenant}/{environment}/" + Segment + "/{session:guid}";

    /// <summary>The address of a session's endpoint, relative to the instance.</summary>
    public static string Path(string tenant, string environment, Guid session) => $"/{tenant}/{environment}/{Segment}/{session}";

    public static IEndpointConventionBuilder MapDotFoundryLiveDebugging(this IEndpointRouteBuilder endpoints)
    {
        var pipeline = endpoints.CreateApplicationBuilder();
        pipeline.UseWebSockets();
        pipeline.Run(HandleAsync);
        return endpoints.Map(Pattern, pipeline.Build()).AllowAnonymous().WithDisplayName("Live debugging");
    }

    private static async Task HandleAsync(HttpContext http)
    {
        if (http.RequestServices.GetService<DebugSessions>() is not { } sessions
            || http.RequestServices.GetService<DebuggingOptions>() is not { Enabled: true })
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        var tenant = http.Request.RouteValues["tenant"] as string;
        var environment = http.Request.RouteValues["environment"] as string;
        if (!Guid.TryParse(http.Request.RouteValues["session"] as string, out var id)
            || sessions.Find(id) is not { Live: { } live } session
            || !string.Equals(session.Environment.Name, environment, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(session.Environment.CustomerCode, tenant, StringComparison.OrdinalIgnoreCase))
        {
            await RefuseAsync(http, StatusCodes.Status404NotFound, LiveDebugErrors.AttachRejected, "There is no open live debug session with that id in this environment.");
            return;
        }
        var header = http.Request.Headers[DebugSessionService.HeaderName].ToString();
        if (session.Row.Token is not { } token || header.Length == 0
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(header), Encoding.UTF8.GetBytes(token)))
        {
            await RefuseAsync(http, StatusCodes.Status401Unauthorized, LiveDebugErrors.AttachRejected, "The debug session token is missing or wrong.");
            return;
        }
        if (session.Environment.Type != EnvironmentType.Sandbox)
        {
            await RefuseAsync(http, StatusCodes.Status403Forbidden, LiveDebugErrors.NotSandbox, "Live debugging is only available in sandbox environments.");
            return;
        }
        if (!http.WebSockets.IsWebSocketRequest)
        {
            await RefuseAsync(http, StatusCodes.Status400BadRequest, LiveDebugErrors.AttachRejected, "Connect with a WebSocket.");
            return;
        }
        if (live.Attached)
        {
            await RefuseAsync(http, StatusCodes.Status409Conflict, LiveDebugErrors.AttachRejected, "A debugger is already attached to this session.");
            return;
        }
        using var socket = await http.WebSockets.AcceptWebSocketAsync();
        try
        {
            await live.AttachAsync(socket, http.RequestAborted);
        }
        catch (InvalidOperationException)
        {
            // Another debugger attached between the check and the handshake.
        }
    }

    private static Task RefuseAsync(HttpContext http, int status, string code, string message)
        => Results.Json(new { error = new { code, message = $"{message} ({code})" } }, statusCode: status).ExecuteAsync(http);
}
