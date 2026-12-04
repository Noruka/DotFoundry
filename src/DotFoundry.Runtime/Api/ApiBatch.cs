using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DotFoundry.Runtime.Api;

/// <summary>
/// <c>POST …/api/{publisher}/{group}/{version}/$batch</c> en el formato JSON de OData 4.01:
/// varias operaciones en una petición. Cada operación se atiende con un <see cref="HttpContext"/> propio que pasa por
/// <see cref="ApiService.HandleAsync"/>, así que permisos, validación, etags y errores son los de esa operación suelta.
/// <list type="bullet">
/// <item>Las operaciones con el mismo <c>atomicityGroup</c> (contiguas) corren en una sola transacción de
/// <see cref="TableService.InTransactionAsync{T}"/>: si una falla, se revierte el grupo y todas responden con su error. La
/// cabecera <c>Isolation: snapshot</c> hace del lote entero un grupo.</item>
/// <item><c>$&lt;id&gt;</c> al principio de una URL es la fila creada por esa operación (<c>$1/contacts</c>); <c>dependsOn</c>
/// exige que las otras (u otros grupos) hayan ido bien, y si no, responde <c>424 Failed Dependency</c>.</item>
/// <item>Fuera de un grupo, un error no para el lote, salvo <c>Prefer: odata.continue-on-error=false</c>.</item>
/// </list>
/// </summary>
internal sealed class ApiBatch(ApiService api, TableService tables)
{
    /// <summary>Operaciones por lote como mucho.</summary>
    public const int MaxRequests = 100;
    public const string Path = "$batch";

    private static readonly string[] Methods = [HttpMethods.Get, HttpMethods.Post, HttpMethods.Patch, HttpMethods.Delete];

    private sealed record Operation(string Id, string Method, string Url, IReadOnlyDictionary<string, string> Headers, string? Body,
        string? Group, IReadOnlyList<string> DependsOn);

    private sealed record Result(string Id, int Status, IReadOnlyDictionary<string, string> Headers, byte[] Body)
    {
        public bool Succeeded => Status is >= 200 and < 300;
    }

    /// <summary>Un error de una operación de un grupo atómico: revierte la transacción del grupo.</summary>
    private sealed class GroupFailed(Result result) : Exception
    {
        public Result Result { get; } = result;
    }

    public async Task RunAsync(HttpContext http, string tenant, string environment, string serviceRoot)
    {
        if (!HttpMethods.IsPost(http.Request.Method))
            throw new ApiService.ApiStatusException(StatusCodes.Status405MethodNotAllowed, "MethodNotAllowed", "$batch only accepts POST.");
        if (http.Request.ContentType is not { } type || !type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
            throw new ApiService.ApiStatusException(StatusCodes.Status415UnsupportedMediaType, "UnsupportedMediaType", "$batch accepts only the JSON format of OData (Content-Type: application/json); multipart/mixed is not supported.");
        var operations = await ReadAsync(http);
        var snapshot = string.Equals(http.Request.Headers["Isolation"].ToString(), "snapshot", StringComparison.OrdinalIgnoreCase);
        var stopOnError = http.Request.Headers["Prefer"].ToString()
            .Split(',', StringSplitOptions.TrimEntries)
            .Any(p => p.Replace(" ", "").Equals("odata.continue-on-error=false", StringComparison.OrdinalIgnoreCase));
        if (snapshot)
            operations = [.. operations.Select(o => o with { Group = "$snapshot" })];
        Validate(operations);

        var results = new Dictionary<string, Result>(StringComparer.Ordinal);
        // El estado de cada grupo atómico, para los dependsOn que apuntan a un grupo.
        var groups = new Dictionary<string, bool>(StringComparer.Ordinal);
        var ordered = new List<Result>();
        for (var i = 0; i < operations.Count;)
        {
            var operation = operations[i];
            if (operation.Group is null)
            {
                var result = await RunOneAsync(http, tenant, environment, serviceRoot, operation, results, groups);
                results[operation.Id] = result;
                ordered.Add(result);
                i++;
                if (stopOnError && !result.Succeeded) break;
                continue;
            }
            var members = operations.Skip(i).TakeWhile(o => o.Group == operation.Group).ToList();
            var groupResults = await RunGroupAsync(http, tenant, environment, serviceRoot, members, results, groups);
            groups[operation.Group] = groupResults.All(r => r.Succeeded);
            foreach (var result in groupResults)
            {
                results[result.Id] = result;
                ordered.Add(result);
            }
            i += members.Count;
            if (stopOnError && !groups[operation.Group]) break;
        }

        http.Response.StatusCode = StatusCodes.Status200OK;
        http.Response.ContentType = "application/json; odata.metadata=minimal; charset=utf-8";
        await using var writer = new Utf8JsonWriter(http.Response.Body);
        writer.WriteStartObject();
        writer.WriteStartArray("responses");
        foreach (var result in ordered)
        {
            writer.WriteStartObject();
            writer.WriteString("id", result.Id);
            writer.WriteNumber("status", result.Status);
            writer.WriteStartObject("headers");
            foreach (var (name, value) in result.Headers)
                writer.WriteString(name, value);
            writer.WriteEndObject();
            if (result.Body.Length > 0)
            {
                writer.WritePropertyName("body");
                using var body = JsonDocument.Parse(result.Body);
                body.RootElement.WriteTo(writer);
            }
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    // ---- Lectura y comprobación del lote ----

    private static async Task<List<Operation>> ReadAsync(HttpContext http)
    {
        using var document = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted);
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("requests", out var requests) || requests.ValueKind != JsonValueKind.Array)
            throw new ApiRequestException("The body of $batch must be {\"requests\": [ … ]}.");
        if (requests.GetArrayLength() > MaxRequests)
            throw new ApiRequestException($"A batch can have at most {MaxRequests} requests; this one has {requests.GetArrayLength()}.", "BatchTooLarge");
        var operations = new List<Operation>();
        foreach (var request in requests.EnumerateArray())
        {
            if (request.ValueKind != JsonValueKind.Object)
                throw new ApiRequestException("Every request of $batch must be a JSON object.");
            string? Text(string name) => request.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            var id = Text("id") ?? throw new ApiRequestException("Every request of $batch needs an \"id\".");
            var method = (Text("method") ?? throw new ApiRequestException($"Request '{id}' of $batch needs a \"method\".")).ToUpperInvariant();
            var url = Text("url") ?? throw new ApiRequestException($"Request '{id}' of $batch needs a \"url\".");
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (request.TryGetProperty("headers", out var given) && given.ValueKind == JsonValueKind.Object)
                foreach (var header in given.EnumerateObject())
                    headers[header.Name] = header.Value.ValueKind == JsonValueKind.String ? header.Value.GetString()! : header.Value.GetRawText();
            var body = request.TryGetProperty("body", out var content) && content.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined
                ? content.GetRawText()
                : null;
            var dependsOn = request.TryGetProperty("dependsOn", out var depends) && depends.ValueKind == JsonValueKind.Array
                ? depends.EnumerateArray().Select(d => d.GetString() ?? string.Empty).ToList()
                : [];
            operations.Add(new Operation(id, method, url, headers, body, Text("atomicityGroup"), dependsOn));
        }
        return operations;
    }

    private static void Validate(List<Operation> operations)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in operations)
            if (!ids.Add(operation.Id))
                throw new ApiRequestException($"Two requests of $batch have the id '{operation.Id}'.");
        if (operations.Select(o => o.Group).OfType<string>().FirstOrDefault(ids.Contains) is { } clash)
            throw new ApiRequestException($"'{clash}' is both a request id and an atomicity group.");

        var earlier = new HashSet<string>(StringComparer.Ordinal);
        var closedGroups = new HashSet<string>(StringComparer.Ordinal);
        string? current = null;
        foreach (var operation in operations)
        {
            if (!Methods.Contains(operation.Method))
                throw new ApiRequestException($"Request '{operation.Id}' uses {operation.Method}; $batch accepts GET, POST, PATCH and DELETE.");
            if (operation.Group != current)
            {
                if (current is not null) closedGroups.Add(current);
                if (operation.Group is not null && closedGroups.Contains(operation.Group))
                    throw new ApiRequestException($"The requests of the atomicity group '{operation.Group}' must be together in the batch.");
                current = operation.Group;
            }
            foreach (var dependency in operation.DependsOn)
                if (!earlier.Contains(dependency) && !closedGroups.Contains(dependency))
                    throw new ApiRequestException($"Request '{operation.Id}' depends on '{dependency}', which is not an earlier request or atomicity group of the batch.");
            earlier.Add(operation.Id);
        }
    }

    // ---- Ejecución ----

    private async Task<List<Result>> RunGroupAsync(HttpContext http, string tenant, string environment, string serviceRoot,
        List<Operation> members, Dictionary<string, Result> results, Dictionary<string, bool> groups)
    {
        var done = new List<Result>();
        try
        {
            await tables.InTransactionAsync(async () =>
            {
                foreach (var operation in members)
                {
                    // Dentro del grupo, $1 y dependsOn ven también lo que el grupo ya hizo.
                    var known = new Dictionary<string, Result>(results, StringComparer.Ordinal);
                    foreach (var result in done) known[result.Id] = result;
                    var outcome = await RunOneAsync(http, tenant, environment, serviceRoot, operation, known, groups);
                    if (!outcome.Succeeded) throw new GroupFailed(outcome);
                    done.Add(outcome);
                }
                return true;
            }, http.RequestAborted);
            return done;
        }
        catch (GroupFailed failed)
        {
            // Se revirtió todo el grupo: cada operación responde con el error de la que falló.
            return [.. members.Select(m => failed.Result with { Id = m.Id })];
        }
    }

    private async Task<Result> RunOneAsync(HttpContext http, string tenant, string environment, string serviceRoot, Operation operation,
        IReadOnlyDictionary<string, Result> results, IReadOnlyDictionary<string, bool> groups)
    {
        foreach (var dependency in operation.DependsOn)
        {
            var ok = results.TryGetValue(dependency, out var previous) ? previous.Succeeded : groups.GetValueOrDefault(dependency);
            if (!ok)
                return Error(operation.Id, StatusCodes.Status424FailedDependency, "FailedDependency", $"Request '{operation.Id}' was not run because '{dependency}' failed.");
        }
        string url;
        try
        {
            url = Resolve(operation, results);
        }
        catch (ApiRequestException ex)
        {
            return Error(operation.Id, StatusCodes.Status400BadRequest, ex.Code, ex.Message);
        }
        var target = Target(http, tenant, environment, serviceRoot, url);
        if (target is null)
            return Error(operation.Id, StatusCodes.Status400BadRequest, "BadRequest",
                $"The url of request '{operation.Id}' is not an API of /{tenant}/{environment}/api/ (a batch cannot leave its environment or contain another $batch).");

        var context = new DefaultHttpContext
        {
            RequestServices = http.RequestServices,
            User = http.User,
            RequestAborted = http.RequestAborted,
        };
        var request = context.Request;
        request.Method = operation.Method;
        request.Scheme = http.Request.Scheme;
        request.Host = http.Request.Host;
        request.PathBase = http.Request.PathBase;
        request.Path = target.Value.Path;
        request.QueryString = new QueryString(target.Value.Query);
        foreach (var (name, value) in operation.Headers)
            request.Headers[name] = value;
        if (operation.Body is not null)
        {
            request.Body = new MemoryStream(Encoding.UTF8.GetBytes(operation.Body));
            if (string.IsNullOrEmpty(request.ContentType)) request.ContentType = "application/json";
        }
        var output = new MemoryStream();
        context.Response.Body = output;
        try
        {
            await api.HandleAsync(context, tenant, environment, target.Value.Publisher, target.Value.Group, target.Value.Version, target.Value.Resource);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Un fallo inesperado de una operación no tumba el lote: responde 500 (y en un grupo, lo revierte).
            return Error(operation.Id, StatusCodes.Status500InternalServerError, "InternalServerError", "The request failed unexpectedly.");
        }

        var headers = new Dictionary<string, string>(StringComparer.Ordinal);
        if (context.Response.ContentType is { } contentType) headers["content-type"] = contentType;
        if (context.Response.Headers.Location.ToString() is { Length: > 0 } location) headers["location"] = location;
        if (context.Response.Headers.ETag.ToString() is { Length: > 0 } etag) headers["etag"] = etag;
        var status = context.Response.StatusCode;
        return new Result(operation.Id, status, headers, IsJson(context.Response.ContentType) ? output.ToArray() : []);
    }

    private static bool IsJson(string? contentType) => contentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>La URL con <c>$id</c> sustituido por la dirección de la fila que creó esa operación (su <c>Location</c>).</summary>
    private static string Resolve(Operation operation, IReadOnlyDictionary<string, Result> results)
    {
        var url = operation.Url;
        if (!url.StartsWith('$') || url.StartsWith("$batch", StringComparison.Ordinal)) return url;
        var end = url.IndexOfAny(['/', '?']);
        var reference = end < 0 ? url[1..] : url[1..end];
        if (!results.TryGetValue(reference, out var previous))
            throw new ApiRequestException($"Request '{operation.Id}' refers to ${reference}, which is not an earlier request of the batch.");
        if (!previous.Headers.TryGetValue("location", out var location))
            throw new ApiRequestException($"Request '{operation.Id}' refers to ${reference}, which did not create a record.");
        return location + (end < 0 ? string.Empty : url[end..]);
    }

    private readonly record struct BatchTarget(string Path, string Query, string Publisher, string Group, string Version, string Resource);

    /// <summary>
    /// A qué API del mismo entorno va una URL: absoluta (<c>https://host/…</c>), desde la raíz (<c>/{tenant}/{entorno}/api/…</c>)
    /// o relativa a la raíz del servicio del lote (<c>companies(…)/accounts</c>). Null si sale del entorno o es otro <c>$batch</c>.
    /// </summary>
    private static BatchTarget? Target(HttpContext http, string tenant, string environment, string serviceRoot, string url)
    {
        var prefix = $"/{tenant}/{environment}/api/";
        string path;
        if (Uri.TryCreate(url, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https")
        {
            if (!string.Equals(absolute.Authority, http.Request.Host.Value, StringComparison.OrdinalIgnoreCase)) return null;
            path = absolute.PathAndQuery;
            var pathBase = http.Request.PathBase.Value ?? string.Empty;
            if (pathBase.Length > 0)
            {
                if (!path.StartsWith(pathBase, StringComparison.OrdinalIgnoreCase)) return null;
                path = path[pathBase.Length..];
            }
        }
        else if (url.StartsWith('/'))
            path = url;
        else
            path = prefix + serviceRoot + "/" + url;
        var queryStart = path.IndexOf('?');
        var query = queryStart < 0 ? string.Empty : path[queryStart..];
        if (queryStart >= 0) path = path[..queryStart];
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var parts = path[prefix.Length..].Split('/', 4);
        if (parts.Length < 3 || parts.Any(p => p.Length == 0 && p != parts[^1])) return null;
        var resource = parts.Length == 4 ? parts[3] : string.Empty;
        if (resource.Trim('/') == Path) return null;
        return new BatchTarget(path, query, parts[0], parts[1], parts[2], resource);
    }

    private static Result Error(string id, int status, string code, string message)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("error");
            writer.WriteString("code", code);
            writer.WriteString("message", message);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return new Result(id, status, new Dictionary<string, string> { ["content-type"] = ApiService.ContentType }, buffer.ToArray());
    }

    public static ApiBatch Create(IServiceProvider services) => new(services.GetRequiredService<ApiService>(), services.GetRequiredService<TableService>());
}
