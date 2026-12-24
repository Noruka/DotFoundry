using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Runtime.Security;
using DotFoundry.Security;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Api;

/// <summary>
/// The OData v4 service of API pages:
/// <c>/{tenant}/{environment}/api/{publisher}/{group}/{version}/companies({id})/{entitySet}</c>. Resolves the environment
/// by name (checking that it belongs to the <c>tenant</c> customer) and the company by its <c>SystemId</c>; from there on
/// everything goes through the same path as the UI: <see cref="TableService"/> (table permissions, hooks, <c>xmin</c>
/// concurrency), <see cref="EventDispatcher.ValidateAsync"/> for each written property and
/// <see cref="PageActionRunner"/> for <c>[ServiceEnabled]</c> actions. Responses are written by hand with
/// <see cref="Utf8JsonWriter"/> in the OData JSON format (<c>odata.metadata=minimal</c>).
/// </summary>
public sealed partial class ApiService(EnvironmentRegistry registry, EnvironmentAccessor session, IServiceProvider services, TimeProvider time)
{
    public const string ContentType = "application/json; odata.metadata=minimal; odata.streaming=true; charset=utf-8";

    /// <summary>
    /// Token claim with an allowed environment (<c>customer/environment</c>). An M2M client limited to some environments has
    /// one per environment and the API rejects the others (403); with none, it can call all of them.
    /// </summary>
    public const string EnvironmentClaim = "dotfoundry:environment";

    /// <summary>
    /// The organization of an API client, if it belongs to one: it can only call that organization's environments,
    /// regardless of its environment list.
    /// </summary>
    public const string OrganizationClaim = "dotfoundry:organization";

    /// <summary>Token claim with the M2M client's <c>client_id</c> (same as <c>SecurityDefaults.ClientIdClaim</c>).</summary>
    public const string ClientIdClaim = "dotfoundry:client_id";
    /// <summary>The <c>Retry-After</c> of a 503 for a transient database failure, in seconds.</summary>
    public const int RetryAfterSeconds = 2;

    private const string ActionPrefix = ApiModel.Namespace + ".";

    [GeneratedRegex(@"^(?<name>[A-Za-z][A-Za-z0-9.]*)(\((?:id=)?(?<id>[^)]*)\))?$")]
    private static partial Regex Segment();

    /// <summary>Serves a request: parses the address, executes and writes the response (or the OData error).</summary>
    public async Task HandleAsync(HttpContext http, string tenant, string environment, string publisher, string group, string version, string? path)
    {
        http.Response.Headers["OData-Version"] = "4.0";
        try
        {
            var runtime = UseEnvironment(http, tenant, environment);
            var model = ApiModel.For(runtime.Models.Current, publisher, group, version)
                ?? throw new ApiStatusException(StatusCodes.Status404NotFound, "NotFound", $"No API is published at {publisher}/{group}/{version}.");
            if (HttpMethods.IsPost(http.Request.Method) && !http.Items.ContainsKey(ApiIdempotency.NestedItem)
                && http.Request.Headers.TryGetValue(ApiIdempotency.Header, out var key))
            {
                var lifetime = TimeSpan.FromHours(services.GetService<PlatformOptions>()?.IdempotencyHours ?? 24);
                await new ApiIdempotency(services.GetRequiredService<IDbContextFactory<Data.PlatformDbContext>>(), time, lifetime)
                    .RunAsync(http, key.ToString(), () => ServeAsync(http, model, tenant, environment, publisher, group, version, path));
                return;
            }
            await ServeAsync(http, model, tenant, environment, publisher, group, version, path);
        }
        catch (Exception ex) when (Error(http, ex) is not null)
        {
            if (http.Response.HasStarted) throw;
            await WriteErrorAsync(http, Error(http, ex)!);
        }
    }

    /// <summary>Runs the request and writes its response, or its OData error for an expected exception.</summary>
    private async Task ServeAsync(HttpContext http, ApiModel model, string tenant, string environment, string publisher, string group, string version, string? path)
    {
        try
        {
            if ((path ?? string.Empty).Trim('/') == ApiBatch.Path)
            {
                await ApiBatch.Create(services).RunAsync(http, tenant, environment, $"{publisher}/{group}/{version}");
                return;
            }
            var request = new ApiRequest(http, model, $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}/{tenant}/{environment}/api/{publisher}/{group}/{version}");
            await DispatchAsync(request, (path ?? string.Empty).Trim('/'));
        }
        catch (Exception ex) when (Error(http, ex) is not null)
        {
            if (http.Response.HasStarted) throw;
            await WriteErrorAsync(http, Error(http, ex)!);
        }
    }

    /// <summary>
    /// The environment in the address (<c>tenant</c> is its customer's code), checked against the environments the token
    /// allows and set in the session without a company. Shared by API pages and subscriptions.
    /// </summary>
    internal EnvironmentRuntime UseEnvironment(HttpContext http, string tenant, string environment)
    {
        var runtime = registry.Find(environment);
        if (runtime is null || runtime.IsControlPlane || !string.Equals(runtime.CustomerCode, tenant, StringComparison.OrdinalIgnoreCase))
            throw new ApiStatusException(StatusCodes.Status404NotFound, "NotFound", $"The environment '{tenant}/{environment}' does not exist.");
        var allowed = http.User.FindAll(EnvironmentClaim).Select(c => c.Value).ToList();
        if (allowed.Count > 0 && !allowed.Contains($"{runtime.CustomerCode}/{runtime.Name}", StringComparer.OrdinalIgnoreCase))
            throw new PermissionDeniedException($"This client cannot use the environment '{tenant}/{environment}'.");
        if (http.User.FindFirst(OrganizationClaim)?.Value is { Length: > 0 } organization && !string.Equals(organization, runtime.CustomerCode, StringComparison.OrdinalIgnoreCase))
            throw new PermissionDeniedException($"This client belongs to another organization and cannot use the environment '{tenant}/{environment}'. ({AdminCenterErrors.ClientEnvironment})");
        session.Use(runtime, company: null);
        // The request is a session of its own for debugging: listed in Active sessions and matched to debug sessions.
        if (services.GetService(typeof(Debugging.ExecutionOrigin)) is Debugging.ExecutionOrigin origin && origin.Kind == Debugging.ExecutionKind.System
            && services.GetService(typeof(Debugging.SessionRegistry)) is Debugging.SessionRegistry sessions
            && services.GetService(typeof(DotFoundry.Extensions.ICurrentUser)) is DotFoundry.Extensions.ICurrentUser user)
        {
            origin.BeginApi(sessions, runtime, user, http.TraceIdentifier, http.User.FindFirst(ClientIdClaim)?.Value,
                http.Request.Headers[Debugging.DebugSessionService.HeaderName].FirstOrDefault(), $"{http.Request.Method} {http.Request.Path}", time);
            // Closing the session cancels the request as if the client had left, except that it still gets an answer.
            var aborted = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, origin.Closed);
            http.Response.RegisterForDispose(aborted);
            http.RequestAborted = aborted.Token;
            http.Response.OnCompleted(() =>
            {
                origin.End();
                return Task.CompletedTask;
            });
        }
        return runtime;
    }

    /// <summary>Writes the OData error for an expected exception and returns true; for any other, writes nothing and returns false.</summary>
    internal static async Task<bool> TryWriteErrorAsync(HttpContext http, Exception ex)
    {
        if (Error(http, ex) is not { } error || http.Response.HasStarted) return false;
        await WriteErrorAsync(http, error);
        return true;
    }

    private static async Task WriteErrorAsync(HttpContext http, ApiError error)
    {
        http.Response.Clear();
        http.Response.Headers["OData-Version"] = "4.0";
        http.Response.StatusCode = error.Status;
        // A transient failure: nothing was saved and the same request may succeed in a moment.
        if (error.Status == StatusCodes.Status503ServiceUnavailable) http.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        http.Response.ContentType = ContentType;
        await using var writer = new Utf8JsonWriter(http.Response.Body);
        writer.WriteStartObject();
        writer.WriteStartObject("error");
        writer.WriteString("code", error.Code);
        writer.WriteString("message", error.Message);
        if (error.Target is not null) writer.WriteString("target", error.Target);
        // Collected errors: one entry each, with the field it is about as the target.
        if (error.Details is { Count: > 1 } details)
        {
            writer.WriteStartArray("details");
            foreach (var detail in details)
            {
                writer.WriteStartObject();
                writer.WriteString("code", detail.Field is null ? "BadRequest" : "ValidationFailed");
                writer.WriteString("message", detail.Message);
                if (detail.Field is not null) writer.WriteString("target", detail.Field);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private sealed record ApiError(int Status, string Code, string Message, string? Target = null)
    {
        public IReadOnlyList<UserError>? Details { get; init; }
    }

    internal sealed class ApiStatusException(int status, string code, string message) : Exception(message)
    {
        public int Status { get; } = status;
        public string Code { get; } = code;
    }

    private sealed record ApiRequest(HttpContext Http, ApiModel Model, string BaseUrl)
    {
        public string Method => Http.Request.Method;
        public Company? Company { get; set; }
        public string CompanyPath => $"{ApiModel.CompaniesSet}({Company!.SystemId})";
    }

    /// <summary>The exception converted to an OData error; null if it is not an expected one (it then becomes a 500).</summary>
    private static ApiError? Error(HttpContext http, Exception ex)
        // Closing the session surfaces in many ways (a cancellation, a cancelled command): they all get the same answer.
        => http.RequestServices?.GetService<Debugging.ExecutionOrigin>()?.Closed.IsCancellationRequested == true
            ? new(StatusCodes.Status403Forbidden, "SessionClosed", $"An administrator closed this call; what it had not saved was discarded. ({Debugging.SessionErrors.Closed})")
            : Error(ex);

    private static ApiError? Error(Exception ex) => ex switch
    {
        ApiStatusException status => new(status.Status, status.Code, status.Message),
        ApiRequestException request => new(StatusCodes.Status400BadRequest, request.Code, request.Message),
        PermissionDeniedException or ActionNotAllowedException => new(StatusCodes.Status403Forbidden, "Forbidden", ex.Message),
        TransientDataException transient => new(StatusCodes.Status503ServiceUnavailable, "ServiceUnavailable", transient.Message),
        ConcurrentChangeException concurrent => new(StatusCodes.Status412PreconditionFailed, "PreconditionFailed", concurrent.Message),
        UnexpectedErrorException unexpected => new(StatusCodes.Status500InternalServerError, "InternalError", unexpected.Message),
        FieldValidationException field => new(StatusCodes.Status400BadRequest, "ValidationFailed", field.Message, field.FieldName),
        CollectedErrorsException collected => new(StatusCodes.Status400BadRequest, "ValidationFailed", collected.Message) { Details = collected.Errors },
        PlatformException platform => new(StatusCodes.Status400BadRequest, "BadRequest", platform.Message),
        DbUpdateConcurrencyException => new(StatusCodes.Status412PreconditionFailed, "PreconditionFailed", "The record was changed by someone else; read it again and retry with its new @odata.etag."),
        JsonException json => new(StatusCodes.Status400BadRequest, "BadRequest", "The body is not valid JSON: " + json.Message),
        // A lock, deadlock or serialization failure that reached here untranslated (a read, or the commit itself).
        _ when TransientErrors.IsTransient(ex) => new(StatusCodes.Status503ServiceUnavailable, "ServiceUnavailable",
            $"The database is busy with the same records; nothing was saved. Retry the request. ({ResilienceErrors.Transient})"),
        _ => null,
    };

    private async Task DispatchAsync(ApiRequest request, string path)
    {
        var http = request.Http;
        if (path.Length == 0)
        {
            RequireMethod(request, HttpMethods.Get);
            await WriteServiceDocumentAsync(request);
            return;
        }
        if (path == "$metadata")
        {
            RequireMethod(request, HttpMethods.Get);
            http.Response.ContentType = "application/xml; charset=utf-8";
            await http.Response.WriteAsync(request.Model.Csdl(), Encoding.UTF8, http.RequestAborted);
            return;
        }

        var segments = path.Split('/').Select(ParseSegment).ToList();
        if (segments[0].Name != ApiModel.CompaniesSet)
            throw new ApiStatusException(StatusCodes.Status404NotFound, "NotFound", $"'{segments[0].Name}' is not a resource of this API; every entity set is under companies({{id}}).");
        var companies = services.GetRequiredService<CompanyService>();
        var all = await companies.ListAsync(http.RequestAborted);
        if (segments[0].Id is null)
        {
            RequireMethod(request, HttpMethods.Get);
            if (segments.Count > 1) throw NotFound(path);
            await WriteCompaniesAsync(request, all, single: false);
            return;
        }
        request.Company = all.FirstOrDefault(c => c.SystemId == segments[0].Id)
            ?? throw new ApiStatusException(StatusCodes.Status404NotFound, "NotFound", $"The company {segments[0].Id} does not exist.");
        session.Use(session.Current, request.Company.Name);
        // Inside an atomic $batch group the transaction is already open: work in this operation's company.
        if (TableService.CurrentTransaction is { } shared) shared.CurrentCompany = request.Company.Name;
        if (segments.Count == 1)
        {
            RequireMethod(request, HttpMethods.Get);
            await WriteCompaniesAsync(request, [request.Company], single: true);
            return;
        }

        var entity = request.Model.FindSet(segments[1].Name) ?? throw NotFound(path);
        RequireRun(entity);
        if (segments.Count == 2)
        {
            if (segments[1].Id is not null)
            {
                await RecordAsync(request, entity, segments[1].Id!.Value, $"{entity.Api.EntitySetName}({segments[1].Id})", scope: null);
                return;
            }
            await CollectionAsync(request, entity, entity.Api.EntitySetName, scope: null);
            return;
        }
        if (segments[1].Id is not { } hostId) throw NotFound(path);

        if (segments.Count == 3 && segments[2].Name.StartsWith(ActionPrefix, StringComparison.Ordinal) && segments[2].Id is null)
        {
            RequireMethod(request, HttpMethods.Post);
            var name = segments[2].Name[ActionPrefix.Length..];
            var action = entity.Api.Actions.GetValueOrDefault(name) ?? throw NotFound(path);
            var runner = services.GetRequiredService<PageActionRunner>();
            if (await FindAsync(entity, hostId) is null) throw RecordNotFound(entity, hostId);
            var (options, fill) = await ActionOptionsAsync(request, action);
            var outcome = await runner.RunAsync(entity.Page, action, ActionTarget.Record(entity.Page.Table, hostId), fill, http.RequestAborted, options: options);
            if (outcome.Link is null)
            {
                http.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }
            // An action that asks to open an address (Hyperlink, such as an embedded page link) returns it as the action's
            // value: {"value": "https://…"}.
            http.Response.StatusCode = StatusCodes.Status200OK;
            http.Response.ContentType = ContentType;
            await using (var writer = new Utf8JsonWriter(http.Response.Body))
            {
                writer.WriteStartObject();
                writer.WriteString("@odata.context", $"{request.BaseUrl}/$metadata#Edm.String");
                writer.WriteString("value", outcome.Link);
                writer.WriteEndObject();
            }
            return;
        }

        if (segments.Count == 3 && entity.Api.Parts.FirstOrDefault(p => p.Name == segments[2].Name) is { } part)
        {
            var target = request.Model.Find(part.Page)!;
            RequireRun(target);
            var host = await FindAsync(entity, hostId) ?? throw RecordNotFound(entity, hostId);
            var scope = new PartScope(part, host.Entity);
            var partPath = $"{entity.Api.EntitySetName}({hostId})/{part.Name}";
            if (segments[2].Id is { } partId)
            {
                await RecordAsync(request, target, partId, $"{partPath}({partId})", scope);
                return;
            }
            await CollectionAsync(request, target, partPath, scope);
            return;
        }
        throw NotFound(path);
    }

    /// <summary>A part navigated from a host row: its rows are those matching the links.</summary>
    private sealed record PartScope(ApiPartMetadata Part, TableEntity Host)
    {
        public IReadOnlyList<ListFilter> Filters => Part.Links
            .Select(l => new ListFilter(l.Part.Key, ListOperator.Equals, l.Host.GetValue(Host)))
            .ToList();

        public bool Matches(TableEntity row) => Part.Links.All(l => Equals(l.Part.GetValue(row), l.Host.GetValue(Host)));
    }

    private sealed record PathSegment(string Name, Guid? Id);

    private static PathSegment ParseSegment(string text)
    {
        var match = Segment().Match(Uri.UnescapeDataString(text));
        if (!match.Success)
            throw new ApiStatusException(StatusCodes.Status404NotFound, "NotFound", $"'{text}' is not a valid path segment.");
        if (!match.Groups["id"].Success)
            return new PathSegment(match.Groups["name"].Value, null);
        var raw = match.Groups["id"].Value.Trim('\'');
        if (!Guid.TryParse(raw, out var id))
            throw new ApiRequestException($"'{raw}' is not a valid id: entities are addressed by their id (a GUID).");
        return new PathSegment(match.Groups["name"].Value, id);
    }

    private static ApiStatusException NotFound(string path)
        => new(StatusCodes.Status404NotFound, "NotFound", $"The resource '{path}' does not exist in this API.");

    private static ApiStatusException RecordNotFound(ApiEntity entity, Guid id)
        => new(StatusCodes.Status404NotFound, "NotFound", $"The {entity.Api.EntityName} {id} does not exist.");

    private static void RequireMethod(ApiRequest request, params string[] methods)
    {
        if (!methods.Contains(request.Method, StringComparer.OrdinalIgnoreCase))
            throw new ApiStatusException(StatusCodes.Status405MethodNotAllowed, "MethodNotAllowed", $"{request.Method} is not allowed here.");
    }

    private void RequireRun(ApiEntity entity)
    {
        if (!(services.GetService<IPermissions>() ?? DenyAllPermissions.Instance).CanRun(entity.Page.ClrType))
            throw new PermissionDeniedException($"You are not allowed to use the API page {entity.Page.Name}.");
    }

    private TableService Tables => services.GetRequiredService<TableService>();

    private Task<TableRecord?> FindAsync(ApiEntity entity, Guid id) => Tables.FindAsync(entity.Page.Table, id);

    // ---- Collections ----

    private async Task CollectionAsync(ApiRequest request, ApiEntity entity, string path, PartScope? scope)
    {
        if (HttpMethods.IsPost(request.Method))
        {
            if (!entity.Api.InsertAllowed) throw NotAllowed(entity, "inserted");
            await InsertAsync(request, entity, path, scope);
            return;
        }
        RequireMethod(request, HttpMethods.Get);
        var http = request.Http;
        var options = ApiQuery.Parse(request.Model, entity, http.Request.Query.ToDictionary(q => q.Key, q => q.Value.ToString()), time.GetUtcNow());
        var query = scope is null ? options.Query : options.Query with { Filters = [.. options.Query.Filters, .. scope.Filters] };
        var page = await Tables.ListAsync(entity.Page.Table, query, options.Count, http.RequestAborted);
        var expanded = await ExpandAsync(request, entity, options.Expand, page.Items);

        http.Response.ContentType = ContentType;
        await using var writer = new Utf8JsonWriter(http.Response.Body);
        writer.WriteStartObject();
        writer.WriteString("@odata.context", $"{request.BaseUrl}/$metadata#{request.CompanyPath}/{path}{SelectContext(options)}");
        if (options.Count) writer.WriteNumber("@odata.count", page.Total);
        writer.WriteStartArray("value");
        foreach (var item in page.Items)
            WriteEntity(writer, entity, item, options, expanded);
        writer.WriteEndArray();
        var take = query.Take ?? int.MaxValue;
        if (page.Items.Count == take && (options.Top is null || options.Top > take))
            writer.WriteString("@odata.nextLink", NextLink(request, options.Keyset ? $"$skiptoken={page.Items[^1].SystemId}" : $"$skip={query.Skip + take}",
                options.Top is { } top ? top - take : null));
        writer.WriteEndObject();
    }

    private static string SelectContext(ApiQueryOptions options)
        => options.Select.Count == 0 ? string.Empty : "(" + string.Join(",", options.Select.Select(s => s.Name)) + ")";

    private static string NextLink(ApiRequest request, string position, int? top)
    {
        var query = request.Http.Request.Query
            .Where(q => q.Key is not "$skip" and not "$skiptoken" and not "$top")
            .Select(q => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(q.Value.ToString())}")
            .Append(position);
        if (top is not null) query = query.Append($"$top={top}");
        return $"{request.Http.Request.Scheme}://{request.Http.Request.Host}{request.Http.Request.PathBase}{request.Http.Request.Path}?{string.Join("&", query)}";
    }

    /// <summary>The rows of each expanded part, by part, read with one query per part for all host rows.</summary>
    private async Task<Dictionary<ApiPartMetadata, IReadOnlyList<TableEntity>>> ExpandAsync(ApiRequest request, ApiEntity entity, IReadOnlyList<ApiPartMetadata> parts, IReadOnlyList<TableEntity> hosts)
    {
        var result = new Dictionary<ApiPartMetadata, IReadOnlyList<TableEntity>>();
        foreach (var part in parts)
        {
            var target = request.Model.Find(part.Page)!;
            RequireRun(target);
            if (hosts.Count == 0 || part.Links.Count == 0)
            {
                result[part] = [];
                continue;
            }
            var first = part.Links[0];
            var values = hosts.Select(h => first.Host.GetValue(h)).Where(v => v is not null).Distinct().Cast<object>().ToList();
            var query = new ListQuery { Filters = [TableQuery.AnyOf(first.Part, values)], Take = hosts.Count * target.Api.PageSize };
            result[part] = values.Count == 0 ? [] : (await Tables.ListAsync(target.Page.Table, query, count: false, request.Http.RequestAborted)).Items;
        }
        return result;
    }

    private static void WriteEntity(Utf8JsonWriter writer, ApiEntity entity, TableEntity row, ApiQueryOptions options,
        IReadOnlyDictionary<ApiPartMetadata, IReadOnlyList<TableEntity>> expanded)
    {
        writer.WriteStartObject();
        WriteProperties(writer, entity, row, options, expanded);
        writer.WriteEndObject();
    }

    private static void WriteProperties(Utf8JsonWriter writer, ApiEntity entity, TableEntity row, ApiQueryOptions? options,
        IReadOnlyDictionary<ApiPartMetadata, IReadOnlyList<TableEntity>>? expanded)
    {
        var fields = options is { Select.Count: > 0 } ? options.Select : entity.Api.Fields;
        foreach (var field in fields)
            ApiJson.Write(writer, field.Name, field.Field.GetValue(row));
        if (options is null || expanded is null) return;
        foreach (var part in options.Expand)
        {
            var scope = new PartScope(part, row);
            writer.WriteStartArray(part.Name);
            foreach (var child in expanded[part].Where(scope.Matches))
            {
                writer.WriteStartObject();
                foreach (var field in part.Page.Api!.Fields)
                    ApiJson.Write(writer, field.Name, field.Field.GetValue(child));
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
    }

    private static string ETag(uint version) => $"W/\"{version.ToString(CultureInfo.InvariantCulture)}\"";

    // ---- Single entity ----

    private async Task RecordAsync(ApiRequest request, ApiEntity entity, Guid id, string path, PartScope? scope)
    {
        var http = request.Http;
        var record = await FindAsync(entity, id);
        if (record is null || (scope is not null && !scope.Matches(record.Entity)))
            throw RecordNotFound(entity, id);
        switch (request.Method.ToUpperInvariant())
        {
            case "GET":
            {
                var options = ApiQuery.Parse(request.Model, entity, http.Request.Query.ToDictionary(q => q.Key, q => q.Value.ToString()), time.GetUtcNow());
                var expanded = await ExpandAsync(request, entity, options.Expand, [record.Entity]);
                await WriteSingleAsync(request, entity, record, path, options, expanded);
                return;
            }
            case "PATCH":
            {
                if (!entity.Api.ModifyAllowed) throw NotAllowed(entity, "modified");
                var version = RequireIfMatch(request, record.Version);
                using var body = await ReadBodyAsync(request);
                var table = entity.Page.Table;
                var keys = table.BusinessKey.ToList();
                var newKey = keys.Select(k => k.GetValue(record.Entity)).ToArray();
                // Field validation runs in the same transaction as the save: what a change reaction writes to other tables is kept
                // only if the record is saved.
                var saved = await Tables.InTransactionAsync(async () =>
                {
                    foreach (var (field, element) in WritableProperties(entity, body.RootElement))
                    {
                        var index = keys.IndexOf(field.Field);
                        if (index >= 0 || table.PrimaryKey.Contains(field.Field))
                        {
                            // A changed key field renames the row, after saving the rest.
                            var value = ApiJson.Read(element, field);
                            if (Equals(value, field.Field.GetValue(record.Entity))) continue;
                            if (index < 0 || !table.AllowRename)
                                throw new FieldValidationException(field.Name, $"{field.Name} is part of the key and {table.Caption} cannot be renamed.");
                            newKey[index] = value;
                            continue;
                        }
                        await Validate(record.Entity, field, element);
                    }
                    var renames = newKey.Where((value, i) => !Equals(value, keys[i].GetValue(record.Entity))).Any();
                    var written = await Tables.SaveAsync(entity.Page, record.Entity, version, http.RequestAborted);
                    return renames ? await Tables.RenameAsync(table, written.Entity.SystemId, written.Version, newKey, http.RequestAborted) : written;
                }, http.RequestAborted);
                var reread = await FindAsync(entity, saved.Entity.SystemId) ?? saved;
                await WriteSingleAsync(request, entity, reread, path, null, null);
                return;
            }
            case "DELETE":
            {
                if (!entity.Api.DeleteAllowed) throw NotAllowed(entity, "deleted");
                var version = RequireIfMatch(request, record.Version);
                await Tables.DeleteAsync(entity.Page.Table, id, version, http.RequestAborted);
                http.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }
            default:
                throw new ApiStatusException(StatusCodes.Status405MethodNotAllowed, "MethodNotAllowed", $"{request.Method} is not allowed here.");
        }
    }

    private async Task WriteSingleAsync(ApiRequest request, ApiEntity entity, TableRecord record, string path, ApiQueryOptions? options,
        IReadOnlyDictionary<ApiPartMetadata, IReadOnlyList<TableEntity>>? expanded, int status = StatusCodes.Status200OK)
    {
        var http = request.Http;
        http.Response.StatusCode = status;
        http.Response.ContentType = ContentType;
        http.Response.Headers.ETag = ETag(record.Version);
        await using var writer = new Utf8JsonWriter(http.Response.Body);
        writer.WriteStartObject();
        writer.WriteString("@odata.context", $"{request.BaseUrl}/$metadata#{request.CompanyPath}/{EntitySetPath(path)}{(options is null ? "" : SelectContext(options))}/$entity");
        writer.WriteString("@odata.etag", ETag(record.Version));
        WriteProperties(writer, entity, record.Entity, options, expanded);
        writer.WriteEndObject();
    }

    /// <summary>An entity's context address: without the last segment's key (<c>accounts(1)</c> → <c>accounts</c>).</summary>
    private static string EntitySetPath(string path)
    {
        var open = path.LastIndexOf('(');
        return open > path.LastIndexOf('/') ? path[..open] : path;
    }

    private static ApiStatusException NotAllowed(ApiEntity entity, string what)
        => new(StatusCodes.Status405MethodNotAllowed, "MethodNotAllowed", $"{entity.Api.EntitySetName} cannot be {what} through this API.");

    /// <summary>
    /// The version used to save: the one in <c>If-Match</c> (<c>W/"123"</c>), which must match the current one, or the current
    /// one with <c>*</c>. Without <c>If-Match</c> the request is rejected: nobody writes without stating which version they read.
    /// </summary>
    private static uint RequireIfMatch(ApiRequest request, uint current)
    {
        var header = request.Http.Request.Headers.IfMatch.ToString().Trim();
        if (header.Length == 0)
            throw new ApiStatusException(StatusCodes.Status428PreconditionRequired, "PreconditionRequired", "This request needs an If-Match header with the @odata.etag of the record (or *).");
        if (header == "*") return current;
        var text = header.StartsWith("W/", StringComparison.Ordinal) ? header[2..] : header;
        if (!uint.TryParse(text.Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out var version))
            throw new ApiRequestException($"'{header}' is not an etag of this API.");
        if (version != current)
            throw new ApiStatusException(StatusCodes.Status412PreconditionFailed, "PreconditionFailed", "The record was changed by someone else; read it again and retry with its new @odata.etag.");
        return version;
    }

    // ---- Writing ----

    /// <summary>
    /// The options of an action with parameters (<see cref="PageActionMetadata.Options"/>), from the request body: each
    /// property is an options field in camelCase and is validated as in the UI dialog; missing ones keep their default value.
    /// Without options, the body cannot contain properties. The body is checked here; the fields are validated by the returned
    /// callback, which the runner calls inside the action's transaction.
    /// </summary>
    private async Task<(TableEntity? Options, Func<TableEntity, Task>? Fill)> ActionOptionsAsync(ApiRequest request, PageActionMetadata action)
    {
        using var reader = new StreamReader(request.Http.Request.Body, Encoding.UTF8);
        var text = await reader.ReadToEndAsync(request.Http.RequestAborted);
        var parameters = ApiMetadata.Parameters(action);
        var options = action.Options is { } table ? PageActionRunner.NewOptions(table) : null;
        if (string.IsNullOrWhiteSpace(text)) return (options, null);
        var body = JsonDocument.Parse(text);
        if (body.RootElement.ValueKind != JsonValueKind.Object)
            throw new ApiRequestException("The body of an action must be a JSON object with its parameters.");
        var given = body.RootElement.EnumerateObject().Where(p => !p.Name.Contains('@')).ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
        body.Dispose();
        foreach (var name in given.Keys.Where(n => parameters.All(p => p.Name != n)))
            throw new ApiRequestException($"'{name}' is not a parameter of {ActionPrefix}{MetadataCompiler.CamelCase(action.Name)}.");
        if (given.Count == 0) return (options, null);
        return (options, async row =>
        {
            foreach (var parameter in parameters)
                if (given.TryGetValue(parameter.Name, out var value))
                    await Validate(row, parameter, value);
        });
    }

    /// <summary>
    /// Inserts the row and, if the body contains parts (<c>"lines": [ … ]</c>), their rows, in a single transaction: OData deep
    /// insert. Each part is inserted after its host, with the links already filled (including a key assigned by a number
    /// series or auto-increment); if any row fails, nothing is kept.
    /// </summary>
    private async Task InsertAsync(ApiRequest request, ApiEntity entity, string path, PartScope? scope)
    {
        var http = request.Http;
        using var body = await ReadBodyAsync(request);
        var (record, parts) = await Tables.InTransactionAsync(() => InsertRowAsync(request, entity, body.RootElement, scope), http.RequestAborted);
        http.Response.Headers.Location = $"{request.BaseUrl}/{request.CompanyPath}/{path}({record.Entity.SystemId})";
        var options = new ApiQueryOptions(new ListQuery(), [], [.. parts.Keys], Count: false, Top: null);
        await WriteSingleAsync(request, entity, record, $"{path}({record.Entity.SystemId})", options, parts, StatusCodes.Status201Created);
    }

    private async Task<(TableRecord Record, Dictionary<ApiPartMetadata, IReadOnlyList<TableEntity>> Parts)> InsertRowAsync(ApiRequest request, ApiEntity entity, JsonElement body, PartScope? scope)
    {
        var http = request.Http;
        var row = EntityTools.New(entity.Page.Table);
        if (scope is not null)
        {
            // The part's links: the new row belongs to the host's.
            foreach (var (partField, hostField) in scope.Part.Links)
                partField.SetValue(row, hostField.GetValue(scope.Host));
        }
        foreach (var (field, element) in WritableProperties(entity, body, parts: true))
        {
            if (scope is not null && scope.Part.Links.Any(l => l.Part == field.Field))
            {
                if (!Equals(ApiJson.Read(element, field), field.Field.GetValue(row)))
                    throw new FieldValidationException(field.Name, $"{field.Name} is set by the navigation and cannot be different.");
                continue;
            }
            await Validate(row, field, element);
        }
        var saved = await Tables.SaveAsync(entity.Page.Table, row, null, http.RequestAborted);

        var parts = new Dictionary<ApiPartMetadata, IReadOnlyList<TableEntity>>();
        foreach (var part in entity.Api.Parts)
        {
            if (!body.TryGetProperty(part.Name, out var items)) continue;
            if (items.ValueKind != JsonValueKind.Array)
                throw new ApiRequestException($"'{part.Name}' must be an array of {part.Page.Api!.EntityName} objects.");
            var target = request.Model.Find(part.Page)!;
            RequireRun(target);
            if (!target.Api.InsertAllowed) throw NotAllowed(target, "inserted");
            var children = new List<TableEntity>();
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    throw new ApiRequestException($"'{part.Name}' must be an array of {part.Page.Api!.EntityName} objects.");
                children.Add((await InsertRowAsync(request, target, item, new PartScope(part, saved.Entity))).Record.Entity);
            }
            parts[part] = children;
        }
        return (await FindAsync(entity, saved.Entity.SystemId) ?? saved, parts);
    }

    private async Task Validate(TableEntity row, ApiFieldMetadata field, JsonElement element)
    {
        try
        {
            await services.GetRequiredService<EventDispatcher>().ValidateAsync(row, field.Field, ApiJson.Read(element, field), cancellationToken: CancellationToken.None);
        }
        catch (FieldValidationException ex) when (ex.FieldName == field.Field.Property.Name || ex.FieldName == field.Field.Key)
        {
            // A field error points to its API name (closedOn), not the property name (ClosedOn).
            throw new FieldValidationException(field.Name, ex.Message);
        }
    }

    private static async Task<JsonDocument> ReadBodyAsync(ApiRequest request)
    {
        if (request.Http.Request.ContentType is { } type && !type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
            throw new ApiStatusException(StatusCodes.Status415UnsupportedMediaType, "UnsupportedMediaType", "The body must be application/json.");
        var document = await JsonDocument.ParseAsync(request.Http.Request.Body, cancellationToken: request.Http.RequestAborted);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            document.Dispose();
            throw new ApiRequestException("The body must be a JSON object with the properties to write.");
        }
        return document;
    }

    /// <summary>
    /// The body properties, in page order (validated field by field in that order), without <c>@odata.*</c> annotations. A
    /// property that does not exist or cannot be written is an error, so the client does not believe it saved something that
    /// was ignored.
    /// </summary>
    private static IEnumerable<(ApiFieldMetadata Field, JsonElement Value)> WritableProperties(ApiEntity entity, JsonElement body, bool parts = false)
    {
        var given = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in body.EnumerateObject())
        {
            if (property.Name.Contains('@')) continue;
            // On insert, a part in the body holds its rows (deep insert); InsertRowAsync inserts them.
            if (parts && entity.Api.Parts.Any(p => p.Name == property.Name)) continue;
            var field = entity.Api.FindField(property.Name);
            if (field is null)
                throw new ApiRequestException(entity.Api.Parts.Any(p => p.Name == property.Name)
                    ? $"'{property.Name}' is a navigation; create its rows with POST on {entity.Api.EntitySetName}({{id}})/{property.Name}, or with the {entity.Api.EntityName} in the same POST."
                    : $"'{property.Name}' is not a property of {entity.Api.EntityName}.");
            if (!field.Writable)
                throw new FieldValidationException(field.Name, $"{field.Name} is read-only.");
            given[property.Name] = property.Value;
        }
        foreach (var field in entity.Api.Fields)
            if (given.TryGetValue(field.Name, out var value))
                yield return (field, value);
    }

    // ---- Service document and companies ----

    private static async Task WriteServiceDocumentAsync(ApiRequest request)
    {
        var http = request.Http;
        http.Response.ContentType = ContentType;
        await using var writer = new Utf8JsonWriter(http.Response.Body);
        writer.WriteStartObject();
        writer.WriteString("@odata.context", $"{request.BaseUrl}/$metadata");
        writer.WriteStartArray("value");
        foreach (var name in new[] { ApiModel.CompaniesSet }.Concat(request.Model.Sets.Keys.Order(StringComparer.Ordinal)))
        {
            writer.WriteStartObject();
            writer.WriteString("name", name);
            writer.WriteString("kind", "EntitySet");
            writer.WriteString("url", name);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static async Task WriteCompaniesAsync(ApiRequest request, IReadOnlyList<Company> companies, bool single)
    {
        var http = request.Http;
        http.Response.ContentType = ContentType;
        await using var writer = new Utf8JsonWriter(http.Response.Body);
        writer.WriteStartObject();
        writer.WriteString("@odata.context", $"{request.BaseUrl}/$metadata#{ApiModel.CompaniesSet}{(single ? "/$entity" : "")}");
        if (!single) writer.WriteStartArray("value");
        foreach (var company in companies)
        {
            if (!single) writer.WriteStartObject();
            writer.WriteString("id", company.SystemId);
            writer.WriteString("name", company.Name);
            writer.WriteString("displayName", company.DisplayName);
            if (!single) writer.WriteEndObject();
        }
        if (!single) writer.WriteEndArray();
        writer.WriteEndObject();
    }
}
