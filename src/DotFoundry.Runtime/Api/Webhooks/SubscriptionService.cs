using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Security;
using DotFoundry.Security;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Api.Webhooks;

/// <summary>
/// <c>/{tenant}/{entorno}/api/v1.0/subscriptions</c>, la API de suscripciones: un cliente M2M se suscribe
/// a los cambios de un conjunto de una página API (<c>POST</c>), las lista (<c>GET</c>, solo las suyas), las renueva
/// (<c>PATCH subscriptions('id')</c>, otros 3 días) y las borra (<c>DELETE</c>). Al crear y al renovar, la plataforma llama a
/// <c>notificationUrl?validationToken=…</c> y espera que el receptor devuelva el token (el <i>handshake</i>). Las filas
/// se escriben sin pasar por los permisos de tabla: lo que se comprueba es que el cliente pueda ejecutar la página API y leer
/// su tabla.
/// </summary>
public sealed partial class SubscriptionService(ApiService api, IServiceProvider services, IHttpClientFactory clients, WebhookOptions options,
    ApiChangeRecorder recorder, TimeProvider time)
{
    public const string Version = "v1.0";
    public const string SetName = "subscriptions";
    /// <summary>Suscripciones por cliente y entorno como mucho.</summary>
    public const int MaxPerClient = 200;

    [GeneratedRegex(@"^subscriptions(\((?<quote>'?)(?<id>[^)']+)\k<quote>\))?$")]
    private static partial Regex Address();

    [GeneratedRegex(@"^companies\((?<id>[0-9A-Fa-f-]{36})\)$")]
    private static partial Regex CompanySegment();

    public async Task HandleAsync(HttpContext http, string tenant, string environment, string resource)
    {
        http.Response.Headers["OData-Version"] = "4.0";
        try
        {
            var runtime = api.UseEnvironment(http, tenant, environment);
            var match = Address().Match(Uri.UnescapeDataString(resource.Trim('/')));
            if (!match.Success)
                throw new ApiService.ApiStatusException(StatusCodes.Status404NotFound, "NotFound", $"The resource '{resource}' does not exist; use subscriptions or subscriptions('id').");
            var client = http.User.FindFirst(ApiService.ClientIdClaim)?.Value;
            if (string.IsNullOrEmpty(client))
                throw new PermissionDeniedException("Only API clients (client credentials) can use subscriptions.");
            var root = $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}/{tenant}/{environment}/api/{Version}";
            var call = new Call(http, runtime, client, root, tenant, environment);
            var id = match.Groups["id"].Success ? match.Groups["id"].Value : null;
            switch (http.Request.Method.ToUpperInvariant(), id)
            {
                case ("GET", null): await ListAsync(call); break;
                case ("POST", null): await CreateAsync(call); break;
                case ("GET", { } one): await WriteAsync(call, await FindAsync(call, one), StatusCodes.Status200OK); break;
                case ("PATCH", { } one): await RenewAsync(call, one); break;
                case ("DELETE", { } one): await DeleteAsync(call, one); break;
                default:
                    throw new ApiService.ApiStatusException(StatusCodes.Status405MethodNotAllowed, "MethodNotAllowed", $"{http.Request.Method} is not allowed here.");
            }
        }
        catch (Exception ex)
        {
            if (!await ApiService.TryWriteErrorAsync(http, ex)) throw;
        }
    }

    private sealed record Call(HttpContext Http, EnvironmentRuntime Runtime, string Client, string Root, string Tenant, string Environment)
    {
        public CancellationToken Aborted => Http.RequestAborted;
    }

    private IDbContextFactory<PlatformDbContext> Factory => services.GetRequiredService<IDbContextFactory<PlatformDbContext>>();

    // ---- Lectura ----

    private async Task ListAsync(Call call)
    {
        await using var context = await Factory.CreateDbContextAsync(call.Aborted);
        var rows = await context.Set<ApiSubscription>().AsNoTracking()
            .Where(s => s.ClientId == call.Client && s.ExpirationDateTime > time.GetUtcNow())
            .OrderBy(s => s.SystemCreatedAt).ToListAsync(call.Aborted);
        call.Http.Response.ContentType = ApiService.ContentType;
        await using var writer = new Utf8JsonWriter(call.Http.Response.Body);
        writer.WriteStartObject();
        writer.WriteString("@odata.context", $"{call.Root}/$metadata#{SetName}");
        writer.WriteStartArray("value");
        foreach (var row in rows)
        {
            writer.WriteStartObject();
            WriteProperties(writer, row);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private async Task<ApiSubscription> FindAsync(Call call, string id)
    {
        await using var context = await Factory.CreateDbContextAsync(call.Aborted);
        return await context.Set<ApiSubscription>().AsNoTracking()
            .FirstOrDefaultAsync(s => s.SubscriptionId == id && s.ClientId == call.Client && s.ExpirationDateTime > time.GetUtcNow(), call.Aborted)
            ?? throw NotFound(id);
    }

    private static ApiService.ApiStatusException NotFound(string id)
        => new(StatusCodes.Status404NotFound, "NotFound", $"The subscription '{id}' does not exist (or has expired).");

    // ---- Alta ----

    private sealed record Target(string Resource, ApiEntity Entity, Company Company);

    private async Task CreateAsync(Call call)
    {
        using var body = await ReadBodyAsync(call.Http);
        var url = Text(body, "notificationUrl") ?? throw new FieldValidationException("notificationUrl", "notificationUrl is required.");
        var resource = Text(body, "resource") ?? throw new FieldValidationException("resource", "resource is required.");
        var state = Text(body, "clientState");
        foreach (var property in body.RootElement.EnumerateObject())
            if (property.Name is not ("notificationUrl" or "resource" or "clientState") && !property.Name.Contains('@'))
                throw new FieldValidationException(property.Name, $"'{property.Name}' cannot be set; a subscription takes notificationUrl, resource and clientState.");
        if (state?.Length > 2048) throw new FieldValidationException("clientState", "clientState is longer than 2048 characters.");
        if (WebhookAddresses.Problem(url, options) is { } problem) throw new FieldValidationException("notificationUrl", problem);
        var target = await ResolveAsync(call, resource);

        await using (var counting = await Factory.CreateDbContextAsync(call.Aborted))
        {
            if (await counting.Set<ApiSubscription>().CountAsync(s => s.ClientId == call.Client, call.Aborted) >= MaxPerClient)
                throw new ApiRequestException($"This client already has {MaxPerClient} subscriptions in the environment; delete one first.", "TooManySubscriptions");
        }
        await HandshakeAsync(url, call.Aborted);

        var now = time.GetUtcNow();
        var row = new ApiSubscription
        {
            SubscriptionId = Guid.NewGuid().ToString("N"),
            ClientId = call.Client,
            NotificationUrl = url,
            Resource = target.Resource,
            ClientState = state,
            SigningSecret = WebhookSignature.NewSecret(),
            ExpirationDateTime = now + options.Lifetime,
            TableName = target.Entity.Page.Table.QualifiedName,
            Company = target.Company.Name,
            CompanyId = target.Company.SystemId,
            Status = ApiSubscriptionStatus.Active,
            CreatedByApi = true,
        };
        await UnitOfWorkScope.RunAsync(Factory, async context =>
        {
            // Avisa de lo que pase desde ahora, no de lo que ya estaba apuntado para otras suscripciones.
            row.LastEntryNo = await context.Set<ApiChange>().MaxAsync(c => (int?)c.EntryNo, call.Aborted) ?? 0;
            context.Add(row);
        }, call.Aborted);
        recorder.Invalidate(call.Runtime.DatabaseName);
        call.Http.Response.Headers.Location = $"{call.Root}/{SetName}('{row.SubscriptionId}')";
        await WriteAsync(call, await FindAsync(call, row.SubscriptionId), StatusCodes.Status201Created, row.SigningSecret);
    }

    /// <summary>
    /// El conjunto suscrito: <c>{publisher}/{group}/{version}/companies({id})/{conjunto}</c>, también con la dirección completa
    /// del mismo entorno o con <c>/{tenant}/{entorno}/api/</c> delante. Tiene que ser una página API de primer nivel que admita
    /// webhooks, y el cliente tiene que poder ejecutarla y leer su tabla.
    /// </summary>
    private async Task<Target> ResolveAsync(Call call, string resource)
    {
        var path = resource.Trim();
        if (Uri.TryCreate(path, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https")
            path = absolute.AbsolutePath;
        var prefix = $"/{call.Tenant}/{call.Environment}/api/";
        // «/api/…» o «api/…» de este entorno, o la dirección completa con el prefijo del entorno.
        if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) path = path[prefix.Length..];
        else if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)) path = path[5..];
        else if (path.StartsWith('/')) throw Invalid("it is not an API of this environment");
        else if (path.StartsWith("api/", StringComparison.OrdinalIgnoreCase)) path = path[4..];
        var parts = Uri.UnescapeDataString(path.Trim('/')).Split('/');
        if (parts.Length != 5) throw Invalid("use {publisher}/{group}/{version}/companies({id})/{entitySet}");
        var model = ApiModel.For(call.Runtime.Models.Current, parts[0], parts[1], parts[2]) ?? throw Invalid($"no API is published at {parts[0]}/{parts[1]}/{parts[2]}");
        var company = CompanySegment().Match(parts[3]);
        if (!company.Success) throw Invalid("the fourth segment must be companies({id})");
        var entity = model.FindSet(parts[4]) ?? throw Invalid($"'{parts[4]}' is not an entity set of {model.Route} (only top-level sets can be subscribed to)");
        if (!entity.Api.WebhooksAllowed)
            throw Invalid($"{entity.Api.EntitySetName} does not allow subscriptions");
        var companyId = Guid.Parse(company.Groups["id"].Value);
        var found = (await services.GetRequiredService<CompanyService>().ListAsync(call.Aborted)).FirstOrDefault(c => c.SystemId == companyId)
            ?? throw Invalid($"the company {companyId} does not exist");
        var permissions = services.GetService<IPermissions>() ?? AllowAllPermissions.Instance;
        if (!permissions.CanRun(entity.Page.ClrType) || !permissions.Can(entity.Page.Table.ClrType, TablePermission.Read))
            throw new PermissionDeniedException($"This client cannot read {entity.Api.EntitySetName}, so it cannot subscribe to it.");
        return new Target($"{model.Route}/companies({companyId})/{entity.Api.EntitySetName}", entity, found);

        static FieldValidationException Invalid(string why) => new("resource", $"The resource is not valid: {why}.");
    }

    /// <summary>
    /// El <i>handshake</i>: <c>POST notificationUrl?validationToken=…</c> sin cuerpo; el receptor tiene que responder 200 con el
    /// token tal cual en el cuerpo, en <see cref="WebhookOptions.HandshakeTimeout"/>.
    /// </summary>
    private async Task HandshakeAsync(string url, CancellationToken cancellationToken)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var address = url + (url.Contains('?') ? "&" : "?") + "validationToken=" + token;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.HandshakeTimeout);
        string answer;
        try
        {
            using var response = await clients.CreateClient(WebhookOptions.HttpClientName).PostAsync(address, content: null, timeout.Token);
            answer = await response.Content.ReadAsStringAsync(timeout.Token);
            if (response.StatusCode != System.Net.HttpStatusCode.OK)
                throw Failed($"it answered {(int)response.StatusCode}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw Failed(ex is TaskCanceledException ? $"it did not answer in {options.HandshakeTimeout.TotalSeconds:0} seconds" : ex.Message);
        }
        if (answer.Trim() != token)
            throw Failed("it did not return the validationToken in the body");

        static FieldValidationException Failed(string why)
            => new("notificationUrl", $"The notification URL did not pass the validation ({why}). It must answer POST ?validationToken=… with 200 and the token as the body.");
    }

    // ---- Renovar y borrar ----

    private async Task RenewAsync(Call call, string id)
    {
        using var body = await ReadBodyAsync(call.Http);
        foreach (var property in body.RootElement.EnumerateObject())
            if (property.Name is not ("notificationUrl" or "clientState") && !property.Name.Contains('@'))
                throw new FieldValidationException(property.Name, $"'{property.Name}' cannot be changed; renew with notificationUrl and clientState.");
        var current = await FindAsync(call, id);
        RequireIfMatch(call.Http, current);
        var url = Text(body, "notificationUrl") ?? current.NotificationUrl;
        var state = body.RootElement.TryGetProperty("clientState", out _) ? Text(body, "clientState") : current.ClientState;
        if (state?.Length > 2048) throw new FieldValidationException("clientState", "clientState is longer than 2048 characters.");
        if (WebhookAddresses.Problem(url, options) is { } problem) throw new FieldValidationException("notificationUrl", problem);
        await HandshakeAsync(url, call.Aborted);

        await UnitOfWorkScope.RunAsync(Factory, async context =>
        {
            var row = await context.Set<ApiSubscription>().FirstOrDefaultAsync(s => s.SubscriptionId == id, call.Aborted) ?? throw NotFound(id);
            if (Etag(row) != Etag(current)) throw Changed();
            row.NotificationUrl = url;
            row.ClientState = state;
            row.ExpirationDateTime = time.GetUtcNow() + options.Lifetime;
            // Renovar también reactiva una suscripción desactivada: el receptor acaba de responder.
            row.Status = ApiSubscriptionStatus.Active;
            row.Attempts = 0;
            row.FailingSince = null;
            row.NextAttemptAt = null;
            row.LastError = null;
        }, call.Aborted);
        recorder.Invalidate(call.Runtime.DatabaseName);
        await WriteAsync(call, await FindAsync(call, id), StatusCodes.Status200OK);
    }

    private async Task DeleteAsync(Call call, string id)
    {
        var current = await FindAsync(call, id);
        RequireIfMatch(call.Http, current);
        await UnitOfWorkScope.RunAsync(Factory, async context =>
        {
            var row = await context.Set<ApiSubscription>().FirstOrDefaultAsync(s => s.SubscriptionId == id, call.Aborted) ?? throw NotFound(id);
            context.Remove(row);
        }, call.Aborted);
        recorder.Invalidate(call.Runtime.DatabaseName);
        call.Http.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    private static void RequireIfMatch(HttpContext http, ApiSubscription current)
    {
        var header = http.Request.Headers.IfMatch.ToString().Trim();
        if (header.Length == 0)
            throw new ApiService.ApiStatusException(StatusCodes.Status428PreconditionRequired, "PreconditionRequired", "This request needs an If-Match header with the @odata.etag of the subscription (or *).");
        if (header != "*" && header != Etag(current)) throw Changed();
    }

    private static ApiService.ApiStatusException Changed()
        => new(StatusCodes.Status412PreconditionFailed, "PreconditionFailed", "The subscription was changed; read it again and retry with its new @odata.etag.");

    // ---- JSON ----

    // La etag sigue a lo que cambia el cliente (cada renovación mueve la caducidad), no a SystemModifiedAt: cada aviso enviado
    // escribe la fila (cursor, intentos) y la etag que guardó el cliente dejaría de valer para renovar o borrar.
    private static string Etag(ApiSubscription row) => $"W/\"{row.ExpirationDateTime.UtcTicks.ToString(CultureInfo.InvariantCulture)}\"";

    private static async Task WriteAsync(Call call, ApiSubscription row, int status, string? signingSecret = null)
    {
        var http = call.Http;
        http.Response.StatusCode = status;
        http.Response.ContentType = ApiService.ContentType;
        http.Response.Headers.ETag = Etag(row);
        await using var writer = new Utf8JsonWriter(http.Response.Body);
        writer.WriteStartObject();
        writer.WriteString("@odata.context", $"{call.Root}/$metadata#{SetName}/$entity");
        WriteProperties(writer, row);
        // La clave de firma solo sale en la respuesta de la creación: después no se puede leer.
        if (signingSecret is not null) writer.WriteString("signingSecret", signingSecret);
        writer.WriteEndObject();
    }

    private static void WriteProperties(Utf8JsonWriter writer, ApiSubscription row)
    {
        writer.WriteString("@odata.etag", Etag(row));
        writer.WriteString("subscriptionId", row.SubscriptionId);
        writer.WriteString("notificationUrl", row.NotificationUrl);
        writer.WriteString("resource", row.Resource);
        if (row.ClientState is null) writer.WriteNull("clientState"); else writer.WriteString("clientState", row.ClientState);
        writer.WriteString("expirationDateTime", row.ExpirationDateTime);
        writer.WriteString("lastModifiedDateTime", row.SystemModifiedAt);
        writer.WriteString("systemCreatedAt", row.SystemCreatedAt);
    }

    private static async Task<JsonDocument> ReadBodyAsync(HttpContext http)
    {
        if (http.Request.ContentType is { } type && !type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
            throw new ApiService.ApiStatusException(StatusCodes.Status415UnsupportedMediaType, "UnsupportedMediaType", "The body must be application/json.");
        var document = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            document.Dispose();
            throw new ApiRequestException("The body must be a JSON object.");
        }
        return document;
    }

    private static string? Text(JsonDocument body, string name)
        => body.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
