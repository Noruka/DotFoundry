using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using DotFoundry.Runtime.Api;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Security;
using DotFoundry.Runtime.Telemetry;
using DotFoundry.Security;
using DotFoundry.Telemetry;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace DotFoundry.Runtime.Mcp;

/// <summary>Which tools an MCP address serves: an environment, and optionally one API route (<c>publisher/group/version</c>).</summary>
public sealed record McpScope(string Tenant, string Environment, string? Route = null)
{
    /// <summary>The scope of a request to <see cref="McpEndpoints.Pattern"/> or <see cref="McpEndpoints.RoutePattern"/>.</summary>
    public static McpScope From(HttpContext http)
    {
        var values = http.Request.RouteValues;
        string? Value(string key) => values.TryGetValue(key, out var value) ? value?.ToString() : null;
        var route = Value("publisher") is { } publisher && Value("group") is { } group && Value("version") is { } version
            ? $"{publisher}/{group}/{version}"
            : null;
        return new McpScope(Value("tenant") ?? string.Empty, Value("environment") ?? string.Empty, route);
    }
}

/// <summary>
/// The environment's MCP server: lists the tools of <see cref="McpCatalog"/> the caller can use and runs a tool call as an
/// API request through <see cref="ApiService"/>, so permissions, validation, events, the change log, webhooks and errors
/// are those of the API. A failed call is a tool result with <c>isError</c> and the API's error, which the agent reads to
/// correct itself; only an unknown tool is a protocol error (<c>DF0620</c>). Every call sends the <c>DFT0014</c> signal.
/// </summary>
public sealed class McpService(ApiService api, CompanyService companies, EnvironmentAccessor session, IServiceProvider services, TimeProvider time,
    ILogger<McpService> logger)
{
    // The text goes inside a JSON-RPC string anyway: keep accents and quotes readable for the agent.
    private static readonly JsonSerializerOptions Compact = new() { WriteIndented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Sets the request's environment, checking the token's environments and organization as the API does, and returns
    /// the tools in scope. Throws the API's exceptions (404 for an unknown environment or route, 403).
    /// </summary>
    public McpCatalog Open(HttpContext http, McpScope scope)
    {
        var runtime = api.UseEnvironment(http, scope.Tenant, scope.Environment);
        if (scope.Route is { } route && route.Split('/') is [var publisher, var group, var version]
            && ApiModel.For(runtime.Models.Current, publisher, group, version) is null)
            throw new ApiService.ApiStatusException(StatusCodes.Status404NotFound, "NotFound", $"No API is published at {route}.");
        return McpCatalog.For(runtime.Models.Current, scope.Route);
    }

    /// <summary>
    /// The tools the caller can use: the companies tool, and those of the API pages it may run whose table permission it
    /// has (Read to list and get, Insert to create, Modify to update, Delete to delete, the action's own permission).
    /// </summary>
    public IReadOnlyList<Tool> ListTools(HttpContext http, McpScope scope)
    {
        var catalog = Open(http, scope);
        var permissions = services.GetService<IPermissions>() ?? AllowAllPermissions.Instance;
        var tables = services.GetRequiredService<TableService>();
        return [.. catalog.Tools
            .Where(t => t.Entity is not { } entity || (permissions.CanRun(entity.Page.ClrType) && tables.Can(entity.Page.Table, Needed(t))))
            .Select(t => t.Definition)];
    }

    private static TablePermission Needed(McpTool tool) => tool.Kind switch
    {
        McpToolKind.Create => TablePermission.Insert,
        McpToolKind.Update => TablePermission.Modify,
        McpToolKind.Delete => TablePermission.Delete,
        McpToolKind.Action when Enum.TryParse<TablePermission>(tool.Action!.EffectivePermission, ignoreCase: true, out var permission) => permission,
        _ => TablePermission.Read,
    };

    /// <summary>Runs a tool call. Throws <see cref="McpProtocolException"/> only for an unknown tool.</summary>
    public async Task<CallToolResult> CallAsync(HttpContext http, McpScope scope, string name, IDictionary<string, JsonElement>? arguments)
    {
        var catalog = Open(http, scope);
        var tool = catalog.Find(name)
            ?? throw new McpProtocolException($"This server has no tool '{name}'; tools/list lists them. ({McpErrors.UnknownTool})", McpErrorCode.InvalidParams);
        var started = time.GetTimestamp();
        int status;
        CallToolResult result;
        try
        {
            var call = new Arguments(tool, arguments);
            (status, result) = await RunAsync(http, scope, tool, call);
        }
        catch (McpArgumentException ex)
        {
            status = StatusCodes.Status400BadRequest;
            result = Failure(status, ex.Code, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The MCP tool {Tool} failed unexpectedly.", tool.Name);
            status = StatusCodes.Status500InternalServerError;
            result = Failure(status, "InternalServerError", "The call failed unexpectedly.");
        }
        Signal(http, tool, status, time.GetElapsedTime(started));
        return result;
    }

    private async Task<(int Status, CallToolResult Result)> RunAsync(HttpContext http, McpScope scope, McpTool tool, Arguments call)
    {
        if (tool.Kind == McpToolKind.Companies)
        {
            var all = await companies.ListAsync(http.RequestAborted);
            var value = new JsonArray([.. all.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .Select(c => (JsonNode)new JsonObject { ["id"] = c.SystemId, ["name"] = c.Name, ["displayName"] = c.DisplayName })]);
            return (StatusCodes.Status200OK, Success(new JsonObject { ["value"] = value }));
        }

        var entity = tool.Entity!;
        var metadata = entity.Api;
        var company = await CompanyAsync(call, http.RequestAborted);
        var set = $"{ApiModel.CompaniesSet}({company.SystemId})/{metadata.EntitySetName}";
        var query = new List<string>();
        void Option(string key, string? value)
        {
            if (value is not null) query.Add($"{key}={Uri.EscapeDataString(value)}");
        }
        string Record() => $"{set}({call.Id()})";
        Dictionary<string, string> IfMatch() => new() { ["If-Match"] = call.Text("etag") ?? "*" };

        ApiSubResponse response;
        string? orderBy = null;
        int? skip = null;
        var top = 0;
        switch (tool.Kind)
        {
            case McpToolKind.List:
                orderBy = call.Text("orderby");
                skip = call.Integer("skip");
                top = Math.Min(call.Integer("top") ?? McpCatalog.DefaultTop, metadata.PageSize);
                Option("$filter", call.Text("filter"));
                Option("$orderby", orderBy);
                Option("$select", call.Names("select"));
                Option("$expand", call.Names("expand"));
                // One row more than asked says whether there is a next page; at the page size, the API's nextLink says it.
                Option("$top", (top < metadata.PageSize ? top + 1 : top).ToString(CultureInfo.InvariantCulture));
                Option("$skip", skip?.ToString(CultureInfo.InvariantCulture));
                Option("$skiptoken", call.Text("skiptoken"));
                if (call.Boolean("count") == true) Option("$count", "true");
                response = await SendAsync(http, scope, tool, HttpMethods.Get, set, query);
                break;
            case McpToolKind.Get:
                Option("$select", call.Names("select"));
                Option("$expand", call.Names("expand"));
                response = await SendAsync(http, scope, tool, HttpMethods.Get, Record(), query);
                break;
            case McpToolKind.Create:
                response = await SendAsync(http, scope, tool, HttpMethods.Post, set, body: call.Object("record", required: true));
                break;
            case McpToolKind.Update:
                response = await SendAsync(http, scope, tool, HttpMethods.Patch, Record(), headers: IfMatch(), body: call.Object("record", required: true));
                break;
            case McpToolKind.Delete:
                response = await SendAsync(http, scope, tool, HttpMethods.Delete, Record(), headers: IfMatch());
                break;
            default:
                response = await SendAsync(http, scope, tool, HttpMethods.Post, $"{Record()}/{ApiModel.Namespace}.{tool.ActionName}", body: call.Object("parameters", required: false));
                break;
        }

        if (!response.Succeeded)
            return (response.Status, Failure(response.Status, response.Body));
        if (response.Body.Length == 0)
            return (response.Status, Success(tool.Kind == McpToolKind.Delete ? new JsonObject { ["deleted"] = true } : new JsonObject { ["done"] = true }));
        var json = JsonNode.Parse(response.Body)!.AsObject();
        json.Remove("@odata.context");
        if (tool.Kind == McpToolKind.List)
        {
            var list = new JsonObject();
            if (json["@odata.count"] is { } count) list["count"] = count.DeepClone();
            var rows = json["value"] as JsonArray ?? [];
            JsonObject? next = null;
            var more = rows.Count > top;
            while (rows.Count > top) rows.RemoveAt(rows.Count - 1);
            if (more && top > 0)
            {
                // Without orderby or skip the API pages by id (the rows come in creation order): continue after the last one.
                next = orderBy is null && skip is null
                    ? new JsonObject { ["skiptoken"] = rows[^1]?["id"]?.DeepClone() }
                    : new JsonObject { ["skip"] = (skip ?? 0) + top };
            }
            else if (json["@odata.nextLink"]?.GetValue<string>() is { } nextLink)
                next = Next(nextLink);
            json.Remove("value");
            list["value"] = rows;
            if (next is not null) list["next"] = next;
            json = list;
        }
        return (response.Status, Success(json));
    }

    private Task<ApiSubResponse> SendAsync(HttpContext http, McpScope scope, McpTool tool, string method, string resource,
        IReadOnlyList<string>? query = null, IReadOnlyDictionary<string, string>? headers = null, string? body = null)
    {
        var route = tool.Entity!.Api;
        return ApiSubRequest.SendAsync(api, http, scope.Tenant, scope.Environment, route.Publisher, route.Group, route.Version, method, resource,
            query is { Count: > 0 } ? "?" + string.Join("&", query) : null, headers, body);
    }

    /// <summary>The company of the call: by id or name, or the only one when the call names none.</summary>
    private async Task<Environments.Company> CompanyAsync(Arguments call, CancellationToken cancellationToken)
    {
        var all = await companies.ListAsync(cancellationToken);
        string Names() => string.Join(", ", all.Select(c => c.Name).Order(StringComparer.OrdinalIgnoreCase));
        if (call.Text("company") is not { Length: > 0 } given)
            return all.Count == 1
                ? all[0]
                : throw new McpArgumentException(McpErrors.CompanyRequired, all.Count == 0
                    ? "This environment has no companies yet."
                    : $"This environment has several companies; say which one in 'company': {Names()}.");
        var match = Guid.TryParse(given, out var id) ? all.FirstOrDefault(c => c.SystemId == id) : null;
        match ??= all.FirstOrDefault(c => string.Equals(c.Name, given, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(c => string.Equals(c.DisplayName, given, StringComparison.OrdinalIgnoreCase));
        return match ?? throw new McpArgumentException(McpErrors.UnknownCompany, $"'{given}' is not a company of this environment: {Names()}.");
    }

    /// <summary>The arguments of the next page, from the API's <c>@odata.nextLink</c> (without its <c>$top</c>).</summary>
    private static JsonObject Next(string nextLink)
    {
        var next = new JsonObject();
        var link = nextLink.IndexOf('?') is var start and >= 0 ? nextLink[start..] : string.Empty;
        foreach (var (key, value) in QueryHelpers.ParseQuery(link))
        {
            var text = value.ToString();
            switch (key)
            {
                case "$skiptoken":
                    next["skiptoken"] = text;
                    break;
                case "$skip" when int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var skip):
                    next["skip"] = skip;
                    break;
            }
        }
        return next;
    }

    private void Signal(HttpContext http, McpTool tool, int status, TimeSpan elapsed)
    {
        if (http.RequestServices.GetService<ExtensionTelemetry>() is not { } hub) return;
        var milliseconds = (long)elapsed.TotalMilliseconds;
        var dimensions = new Dictionary<string, string>
        {
            ["tool"] = tool.Name,
            ["operation"] = tool.Kind.ToString().ToLowerInvariant(),
            ["status"] = status.ToString(CultureInfo.InvariantCulture),
            ["durationMs"] = milliseconds.ToString(CultureInfo.InvariantCulture),
        };
        if (tool.Entity is { } entity) dimensions["entitySet"] = entity.Api.EntitySetName;
        var client = http.User.FindFirst(ApiService.ClientIdClaim)?.Value;
        hub.Emit(new TelemetryEvent(TelemetrySignals.McpToolCalled, $"The MCP tool {tool.Name} answered {status} in {milliseconds} ms.",
            status >= StatusCodes.Status500InternalServerError ? TelemetrySeverity.Warning : TelemetrySeverity.Information)
        {
            Extension = tool.Entity is { } page ? ExtensionTelemetry.ExtensionOf(session.Current.Models.Current, page.Page.ClrType) : null,
            Dimensions = dimensions,
            InstanceOnly = client is null ? null : new Dictionary<string, string> { ["dotfoundry.client_id"] = client },
        });
    }

    private static CallToolResult Success(JsonNode json)
        => new() { Content = [new TextContentBlock { Text = json.ToJsonString(Compact) }] };

    /// <summary>A failed call: the API's status and its error, as the agent reads them.</summary>
    private static CallToolResult Failure(int status, byte[] body)
    {
        var json = new JsonObject { ["status"] = status };
        if (body.Length > 0 && JsonNode.Parse(body) is JsonObject error && error["error"] is { } detail)
            json["error"] = detail.DeepClone();
        return new() { IsError = true, Content = [new TextContentBlock { Text = json.ToJsonString(Compact) }] };
    }

    private static CallToolResult Failure(int status, string code, string message)
    {
        var json = new JsonObject { ["status"] = status, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
        return new() { IsError = true, Content = [new TextContentBlock { Text = json.ToJsonString(Compact) }] };
    }

    /// <summary>A missing, unknown or wrongly typed argument (<c>DF0621</c>), or a company problem (<c>DF0622</c>, <c>DF0623</c>).</summary>
    private sealed class McpArgumentException(string code, string message) : Exception($"{message} ({code})")
    {
        public string Code { get; } = code;
    }

    /// <summary>A call's arguments, checked against the tool's schema: unknown ones are refused.</summary>
    private sealed class Arguments
    {
        private readonly IDictionary<string, JsonElement> _values;

        public Arguments(McpTool tool, IDictionary<string, JsonElement>? values)
        {
            _values = values ?? new Dictionary<string, JsonElement>();
            var known = tool.Definition.InputSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var name in _values.Keys.Where(k => !known.Contains(k)))
                throw Invalid($"'{name}' is not an argument of {tool.Name}" + (known.Count > 0 ? $"; it takes {string.Join(", ", known.Order(StringComparer.Ordinal))}." : "; it takes none."));
        }

        private bool TryGet(string name, out JsonElement value)
            => _values.TryGetValue(name, out value) && value.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined;

        public string? Text(string name)
        {
            if (!TryGet(name, out var value)) return null;
            return value.ValueKind == JsonValueKind.String ? value.GetString() : throw Invalid($"'{name}' must be text.");
        }

        /// <summary>Names separated by commas, given as text or as an array of texts.</summary>
        public string? Names(string name)
        {
            if (!TryGet(name, out var value)) return null;
            if (value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(v => v.ValueKind == JsonValueKind.String))
                return string.Join(",", value.EnumerateArray().Select(v => v.GetString()));
            return Text(name);
        }

        public int? Integer(string name)
        {
            if (!TryGet(name, out var value)) return null;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= 0) return number;
            if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out number)) return number;
            throw Invalid($"'{name}' must be a whole number, 0 or more.");
        }

        public bool? Boolean(string name)
        {
            if (!TryGet(name, out var value)) return null;
            return value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw Invalid($"'{name}' must be true or false."),
            };
        }

        public Guid Id()
        {
            if (Text("id") is not { } text) throw Invalid("'id' is required: the id of the record.");
            return Guid.TryParse(text, out var id) ? id : throw Invalid($"'id' must be the id of a record (a uuid), not '{text}'.");
        }

        /// <summary>A JSON object argument as the body of the API request.</summary>
        public string? Object(string name, bool required)
        {
            if (!TryGet(name, out var value))
                return required ? throw Invalid($"'{name}' is required.") : null;
            // Some clients send nested objects as JSON text.
            if (value.ValueKind == JsonValueKind.String)
            {
                try
                {
                    using var parsed = JsonDocument.Parse(value.GetString()!);
                    if (parsed.RootElement.ValueKind == JsonValueKind.Object) return parsed.RootElement.GetRawText();
                }
                catch (JsonException)
                {
                }
            }
            return value.ValueKind == JsonValueKind.Object ? value.GetRawText() : throw Invalid($"'{name}' must be an object.");
        }

        private static McpArgumentException Invalid(string message) => new(McpErrors.InvalidArguments, message);
    }
}
