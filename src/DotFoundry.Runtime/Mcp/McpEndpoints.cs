using System.Reflection;
using DotFoundry.Runtime.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DotFoundry.Runtime.Mcp;

/// <summary>
/// The MCP server of each environment (Model Context Protocol, Streamable HTTP, stateless):
/// <c>/{tenant}/{environment}/mcp</c> serves the tools of every API route of the environment, and
/// <c>/{tenant}/{environment}/mcp/{publisher}/{group}/{version}</c> those of one route. It is an API client like any
/// other: the host requires the same token with <c>RequireAuthorization(SecurityDefaults.ApiPolicy)</c> on the returned
/// group, and calls count against the same rate limit as the API.
/// </summary>
public static class McpEndpoints
{
    public const string Pattern = "/{tenant}/{environment}/mcp";
    public const string RoutePattern = Pattern + "/{publisher}/{group}/{version}";

    /// <summary>The server's name in the MCP handshake.</summary>
    public const string ServerName = "dotfoundry";

    private const string Instructions =
        "This server works on the data of one DotFoundry environment through its API pages, with the permissions of the API "
        + "client that signed in. Every record belongs to a company: " + McpCatalog.CompaniesTool + " lists them and the other tools "
        + "take its name in 'company', which can be left out when there is only one. The *_list tools take OData filters and "
        + "return 'next' when there are more records: call again with the same arguments plus those of 'next'. Pass the "
        + "@odata.etag of a record you read to *_update and *_delete so that they fail if someone changed it meanwhile. "
        + "A failed call returns the error of the validation or permission that stopped it, with nothing saved.";

    private static readonly string Version = typeof(McpEndpoints).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    public static IServiceCollection AddDotFoundryMcp(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<McpService>();
        services.AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation { Name = ServerName, Title = "DotFoundry", Version = Version };
                options.ServerInstructions = Instructions;
            })
            // Stateless: any instance can answer any request, and every request carries its own token.
            .WithHttpTransport(options => options.Stateless = true)
            .WithListToolsHandler((request, _) =>
            {
                var (http, mcp) = Request(request.Services);
                return ValueTask.FromResult(new ListToolsResult { Tools = [.. mcp.ListTools(http, McpScope.From(http))] });
            })
            .WithCallToolHandler(async (request, _) =>
            {
                var (http, mcp) = Request(request.Services);
                var call = request.Params ?? throw new McpProtocolException("tools/call needs its parameters.", McpErrorCode.InvalidParams);
                return await mcp.CallAsync(http, McpScope.From(http), call.Name, call.Arguments);
            });
        return services;
    }

    /// <summary>
    /// Maps both addresses. Before the MCP handler, each request checks its environment (and route) as the API does, so an
    /// unknown environment is a 404 and a client without access to it a 403.
    /// </summary>
    public static RouteGroupBuilder MapDotFoundryMcp(this IEndpointRouteBuilder endpoints)
    {
        var routes = endpoints.MapGroup(string.Empty);
        routes.RequireRateLimiting(ApiEndpoints.RatePolicy);
        routes.DisableAntiforgery();
        foreach (var pattern in new[] { Pattern, RoutePattern })
        {
            routes.MapMcp(pattern).Add(endpoint => endpoint.RequestDelegate = Guard(endpoint.RequestDelegate!));
            // A stateless server has no stream to open and no session to close; without these, the page router would answer.
            routes.MapMethods(pattern, [HttpMethods.Get, HttpMethods.Delete], () => Results.StatusCode(StatusCodes.Status405MethodNotAllowed));
        }
        return routes;
    }

    private static RequestDelegate Guard(RequestDelegate next) => async http =>
    {
        try
        {
            http.RequestServices.GetRequiredService<McpService>().Open(http, McpScope.From(http));
        }
        catch (Exception ex)
        {
            if (await ApiService.TryWriteErrorAsync(http, ex)) return;
            throw;
        }
        await next(http);
    };

    private static (HttpContext Http, McpService Mcp) Request(IServiceProvider? services)
    {
        var http = services?.GetService<IHttpContextAccessor>()?.HttpContext
            ?? throw new McpProtocolException("The MCP server only answers over HTTP.", McpErrorCode.InternalError);
        return (http, http.RequestServices.GetRequiredService<McpService>());
    }
}
