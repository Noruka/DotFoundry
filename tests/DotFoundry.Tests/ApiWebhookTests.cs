using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Runtime.Api;
using DotFoundry.Runtime.Api.Webhooks;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tests.Support;
using static DotFoundry.Tests.Support.ApiClient;

namespace DotFoundry.Tests;

/// <summary>
/// Suscripciones a cambios de la API (webhooks) sobre las páginas API de <c>Northwind.Crm</c>: el <i>handshake</i>, lo que ve
/// cada cliente, los avisos que salen de cada cambio confirmado (y no de los revertidos), reintentos, desactivación y la
/// defensa contra URLs internas.
/// </summary>
public class ApiWebhookTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string Hook = "https://hooks.test/crm";

    /// <summary>Un receptor de webhooks en memoria: responde el <i>handshake</i> y guarda los avisos.</summary>
    private sealed class Receiver : HttpMessageHandler
    {
        public ConcurrentQueue<(string Url, JsonElement Body)> Notifications { get; } = new();
        public ConcurrentQueue<string> Handshakes { get; } = new();
        /// <summary>El cuerpo tal como llegó y sus cabeceras de firma (03/12/2026).</summary>
        public ConcurrentQueue<(string Text, string? Timestamp, string? Signature)> Signed { get; } = new();
        public HttpStatusCode NotificationStatus { get; set; } = HttpStatusCode.Accepted;
        public bool EchoToken { get; set; } = true;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
            if (query["validationToken"] is { } token)
            {
                Handshakes.Enqueue(request.RequestUri.ToString());
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(EchoToken ? token : "nope", Encoding.UTF8, "text/plain") };
            }
            var text = await request.Content!.ReadAsStringAsync(cancellationToken);
            Signed.Enqueue((text, request.Headers.TryGetValues(WebhookSignature.TimestampHeader, out var ts) ? ts.Single() : null,
                request.Headers.TryGetValues(WebhookSignature.SignatureHeader, out var sig) ? sig.Single() : null));
            Notifications.Enqueue((request.RequestUri.ToString(), JsonDocument.Parse(text).RootElement.Clone()));
            return new HttpResponseMessage(NotificationStatus);
        }
    }

    private static ClaimsPrincipal Client(string id)
        => new(new ClaimsIdentity([new Claim(ApiService.ClientIdClaim, id)], "Bearer"));

    private sealed record Setup(ServiceProvider Provider, string Company, Receiver Receiver, FakeTimeProvider Clock) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Provider.DisposeAsync();
        public Task<int> DispatchAsync() => Provider.GetRequiredService<WebhookDispatcher>().RunOnceAsync();
    }

    private async Task<Setup> StartAsync(Action<WebhookOptions>? configure = null)
    {
        var receiver = new Receiver();
        // En segundos enteros: PostgreSQL guarda microsegundos y las horas se comparan tal cual.
        var clock = new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        var options = new WebhookOptions { AllowHttp = true };
        configure?.Invoke(options);
        var provider = PlatformServices.Build(pg, clock, services =>
        {
            services.AddSingleton(options);
            services.AddHttpClient(WebhookOptions.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => receiver);
        }, SampleExtensionsCompilerTests.Assemblies);
        await PlatformServices.StartAsync(provider);
        // Cada prueba empieza sin suscripciones ni cambios pendientes de otra.
        await using (var scope = provider.CreateAsyncScope())
        {
            var registry = scope.ServiceProvider.GetRequiredService<EnvironmentRegistry>();
            scope.ServiceProvider.GetRequiredService<EnvironmentAccessor>().Use(registry.Find("production")!, company: null);
            await using var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
            await context.Set<ApiSubscription>().ExecuteDeleteAsync();
            await context.Set<ApiChange>().ExecuteDeleteAsync();
        }
        provider.GetRequiredService<ApiChangeRecorder>().Invalidate(pg.DatabaseName + "_default_production");
        return new Setup(provider, await MainCompanyAsync(provider), receiver, clock);
    }

    private static async Task<ApiResponse> SubscriptionsAsync(Setup setup, string method, string path = "subscriptions", object? body = null, string client = "erp", string? ifMatch = null)
    {
        await using var scope = setup.Provider.CreateAsyncScope();
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = scope.ServiceProvider, User = Client(client) };
        http.Request.Method = method;
        http.Request.Scheme = "https";
        http.Request.Host = new Microsoft.AspNetCore.Http.HostString("erp.test");
        http.Request.Path = $"/default/production/api/v1.0/{path}";
        if (body is not null)
        {
            http.Request.ContentType = "application/json";
            http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body)));
        }
        if (ifMatch is not null) http.Request.Headers.IfMatch = ifMatch;
        var output = new MemoryStream();
        http.Response.Body = output;
        await scope.ServiceProvider.GetRequiredService<SubscriptionService>().HandleAsync(http, "default", "production", path);
        return new ApiResponse(http.Response.StatusCode, Encoding.UTF8.GetString(output.ToArray()), http.Response.Headers);
    }

    private static Task<ApiResponse> SubscribeAsync(Setup setup, string set = "accounts", string url = Hook, string client = "erp")
        => SubscriptionsAsync(setup, "POST", body: new { notificationUrl = url, resource = $"{Route}/{setup.Company}/{set}", clientState = "secret-42" }, client: client);

    [Fact]
    public async Task A_client_subscribes_after_the_handshake_and_sees_only_its_own_subscriptions()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();

        var created = await SubscribeAsync(setup);
        Assert.Equal(201, created.Status);
        var id = created.Json.GetProperty("subscriptionId").GetString()!;
        Assert.Single(setup.Receiver.Handshakes);
        Assert.StartsWith(Hook + "?validationToken=", setup.Receiver.Handshakes.Single());
        Assert.Equal($"{Route}/{setup.Company}/accounts", created.Json.GetProperty("resource").GetString());
        Assert.Equal("secret-42", created.Json.GetProperty("clientState").GetString());
        Assert.Equal(setup.Clock.GetUtcNow().AddDays(3), created.Json.GetProperty("expirationDateTime").GetDateTimeOffset());
        Assert.EndsWith($"/subscriptions('{id}')", created.Headers.Location.ToString());

        Assert.Single((await SubscriptionsAsync(setup, "GET")).Json.GetProperty("value").EnumerateArray());
        Assert.Empty((await SubscriptionsAsync(setup, "GET", client: "other")).Json.GetProperty("value").EnumerateArray());
        Assert.Equal(200, (await SubscriptionsAsync(setup, "GET", $"subscriptions('{id}')")).Status);
        Assert.Equal(404, (await SubscriptionsAsync(setup, "GET", $"subscriptions('{id}')", client: "other")).Status);
        Assert.Equal(404, (await SubscriptionsAsync(setup, "DELETE", $"subscriptions('{id}')", client: "other", ifMatch: "*")).Status);

        // Renovar: otros tres días desde ahora, con la etag que se leyó.
        setup.Clock.Advance(TimeSpan.FromDays(2));
        var etag = created.Json.GetProperty("@odata.etag").GetString();
        Assert.Equal(428, (await SubscriptionsAsync(setup, "PATCH", $"subscriptions('{id}')", new { clientState = "new" })).Status);
        var renewed = await SubscriptionsAsync(setup, "PATCH", $"subscriptions('{id}')", new { clientState = "new" }, ifMatch: etag);
        Assert.Equal(200, renewed.Status);
        Assert.Equal(setup.Clock.GetUtcNow().AddDays(3), renewed.Json.GetProperty("expirationDateTime").GetDateTimeOffset());
        Assert.Equal("new", renewed.Json.GetProperty("clientState").GetString());
        Assert.Equal(2, setup.Receiver.Handshakes.Count);
        Assert.Equal(412, (await SubscriptionsAsync(setup, "DELETE", $"subscriptions('{id}')", ifMatch: etag)).Status);
        Assert.Equal(204, (await SubscriptionsAsync(setup, "DELETE", $"subscriptions('{id}')", ifMatch: renewed.Json.GetProperty("@odata.etag").GetString())).Status);
        Assert.Empty((await SubscriptionsAsync(setup, "GET")).Json.GetProperty("value").EnumerateArray());

        // El recurso también se escribe, con «/api/» delante, o con la dirección completa del entorno.
        foreach (var prefix in new[] { "/api/", "api/", "https://host/default/production/api/" })
        {
            var other = await SubscriptionsAsync(setup, "POST", body: new { notificationUrl = Hook, resource = $"{prefix}{Route}/{setup.Company}/accounts" });
            Assert.Equal(201, other.Status);
            Assert.Equal($"{Route}/{setup.Company}/accounts", other.Json.GetProperty("resource").GetString());
        }
        Assert.Equal(400, (await SubscriptionsAsync(setup, "POST", body: new { notificationUrl = Hook, resource = $"/other/production/api/{Route}/{setup.Company}/accounts" })).Status);
    }

    [Fact]
    public async Task Invalid_subscriptions_are_rejected()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();

        static string Target(ApiResponse response) => response.Json.GetProperty("error").GetProperty("target").GetString()!;
        // Una parte no es un conjunto de primer nivel; la empresa tiene que existir; la ruta, publicarse.
        var part = await SubscriptionsAsync(setup, "POST", body: new { notificationUrl = Hook, resource = $"{Route}/{setup.Company}/accounts(00000000-0000-0000-0000-000000000001)/contacts" });
        Assert.Equal(400, part.Status);
        Assert.Equal("resource", Target(part));
        Assert.Equal(400, (await SubscriptionsAsync(setup, "POST", body: new { notificationUrl = Hook, resource = $"{Route}/companies({Guid.Empty})/accounts" })).Status);
        Assert.Equal(400, (await SubscriptionsAsync(setup, "POST", body: new { notificationUrl = Hook, resource = $"acme/none/v1.0/{setup.Company}/accounts" })).Status);
        Assert.Equal(400, (await SubscriptionsAsync(setup, "POST", body: new { notificationUrl = Hook, resource = $"{Route}/{setup.Company}/accounts", expirationDateTime = "2030-01-01" })).Status);

        // El receptor tiene que devolver el token.
        setup.Receiver.EchoToken = false;
        var handshake = await SubscribeAsync(setup);
        Assert.Equal(400, handshake.Status);
        Assert.Equal("notificationUrl", Target(handshake));
        Assert.Contains("validationToken", handshake.Json.GetProperty("error").GetProperty("message").GetString());

        // Sin client_id no hay suscripciones (solo los clientes M2M); y fuera de subscriptions no hay nada.
        Assert.Equal(403, (await SubscriptionsAsync(setup, "GET", client: "")).Status);
        Assert.Equal(404, (await SubscriptionsAsync(setup, "GET", "things")).Status);
    }

    [Fact]
    public async Task Notification_urls_cannot_point_inside_the_network()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync(o => o.AllowHttp = false);

        foreach (var url in new[] { "http://hooks.test/crm", "https://127.0.0.1/x", "https://10.1.2.3/x", "https://[::1]/x", "https://169.254.169.254/latest", "https://user:pw@hooks.test/x", "ftp://hooks.test/x" })
        {
            var response = await SubscribeAsync(setup, url: url);
            Assert.Equal(400, response.Status);
            Assert.Equal("notificationUrl", response.Json.GetProperty("error").GetProperty("target").GetString());
        }
        Assert.Empty(setup.Receiver.Handshakes);
        Assert.False(WebhookAddresses.IsPrivate(IPAddress.Parse("20.50.2.1")));
        Assert.True(WebhookAddresses.IsPrivate(IPAddress.Parse("192.168.1.10")));
        Assert.True(WebhookAddresses.IsPrivate(IPAddress.Parse("::ffff:172.20.0.5")));
        Assert.True(WebhookAddresses.IsPrivate(IPAddress.Parse("fd00::1")));
        // IPv4 escondida en NAT64 o 6to4 (03/12/2026, auditoría S-08), y Teredo.
        Assert.True(WebhookAddresses.IsPrivate(IPAddress.Parse("64:ff9b::a9fe:a9fe")));
        Assert.True(WebhookAddresses.IsPrivate(IPAddress.Parse("2002:c0a8:0101::1")));
        Assert.False(WebhookAddresses.IsPrivate(IPAddress.Parse("2002:1432:0201::1")));
        Assert.True(WebhookAddresses.IsPrivate(IPAddress.Parse("2001:0:4136:e378::1")));
    }

    [Fact]
    public async Task Committed_changes_are_notified_once_and_rolled_back_ones_never()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        var company = setup.Company;
        var subscribed = await SubscribeAsync(setup);
        var id = subscribed.Json.GetProperty("subscriptionId").GetString();
        var signingSecret = subscribed.Json.GetProperty("signingSecret").GetString()!;
        Assert.Equal(0, await setup.DispatchAsync());

        var created = await SendAsync(setup.Provider, "POST", $"{company}/accounts", new { displayName = "Hooked Inc", type = "Prospect" });
        var createdId = created.Json.GetProperty("id").GetString();
        var existing = (await SendAsync(setup.Provider, "GET", $"{company}/accounts?$filter=number eq 'NW-1000'")).Json.GetProperty("value")[0];
        var existingId = existing.GetProperty("id").GetString();
        // Dos cambios de la misma fila se funden en un aviso.
        await SendAsync(setup.Provider, "PATCH", $"{company}/accounts({existingId})", new { city = "Porto" }, "*");
        await SendAsync(setup.Provider, "PATCH", $"{company}/accounts({existingId})", new { city = "Faro" }, "*");
        // Creada y borrada antes del aviso: nada.
        var brief = await SendAsync(setup.Provider, "POST", $"{company}/accounts", new { displayName = "Brief Ltd", type = "Prospect" });
        Assert.Equal(204, (await SendAsync(setup.Provider, "DELETE", $"{company}/accounts({brief.Json.GetProperty("id").GetString()})", ifMatch: "*")).Status);
        // Otra tabla (contactos) no es de esta suscripción.
        await SendAsync(setup.Provider, "POST", $"{company}/accounts({createdId})/contacts", new { displayName = "Not Notified" });
        // Revertido: un grupo atómico que falla no deja rastro.
        await SendAsync(setup.Provider, "POST", "$batch", new
        {
            requests = new object[]
            {
                new { id = "1", method = "POST", url = $"{company}/accounts", atomicityGroup = "g", body = new { displayName = "Never Ltd", type = "Customer" } },
                new { id = "2", method = "POST", url = $"{company}/accounts", atomicityGroup = "g", body = new { displayName = "Never Two", type = "Friend" } },
            },
        });

        setup.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(1, await setup.DispatchAsync());
        var (url, body) = Assert.Single(setup.Receiver.Notifications);
        Assert.Equal(Hook, url);
        // Firmado con la clave de la suscripción (auditoría S-08); la clave no se vuelve a leer.
        var (text, timestamp, signature) = Assert.Single(setup.Receiver.Signed);
        Assert.Equal(setup.Clock.GetUtcNow().ToUnixTimeSeconds().ToString(), timestamp);
        Assert.Equal(WebhookSignature.Compute(signingSecret, Encoding.UTF8.GetBytes(text), long.Parse(timestamp!)), signature);
        Assert.False((await SubscriptionsAsync(setup, "GET", $"subscriptions('{id}')")).Json.TryGetProperty("signingSecret", out _));
        var items = body.GetProperty("value").EnumerateArray().ToList();
        Assert.All(items, i => Assert.Equal(id, i.GetProperty("subscriptionId").GetString()));
        Assert.All(items, i => Assert.Equal("secret-42", i.GetProperty("clientState").GetString()));
        var changes = items.ToDictionary(i => i.GetProperty("resource").GetString()!, i => i.GetProperty("changeType").GetString());
        Assert.Equal(new Dictionary<string, string?>
        {
            [$"{Route}/{company}/accounts({createdId})"] = "created",
            [$"{Route}/{company}/accounts({existingId})"] = "updated",
        }, changes);

        // Nada nuevo: nada que avisar, y la bandeja queda vacía.
        Assert.Equal(0, await setup.DispatchAsync());
        Assert.Single(setup.Receiver.Notifications);
        Assert.Equal(0, await ChangesAsync(setup));

        // Un borrado llega como deleted.
        Assert.Equal(204, (await SendAsync(setup.Provider, "DELETE", $"{company}/accounts({createdId})", ifMatch: "*")).Status);
        Assert.Equal(1, await setup.DispatchAsync());
        var deleted = setup.Receiver.Notifications.Last().Body.GetProperty("value")[0];
        Assert.Equal("deleted", deleted.GetProperty("changeType").GetString());

        // Los avisos escriben la suscripción, pero la etag que guardó el cliente sigue valiendo para borrarla.
        Assert.Equal(204, (await SubscriptionsAsync(setup, "DELETE", $"subscriptions('{id}')", ifMatch: subscribed.Json.GetProperty("@odata.etag").GetString())).Status);
    }

    [Fact]
    public async Task Many_changes_become_one_collection_notification()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync(o => o.MaxChanges = 2);
        await SubscribeAsync(setup);
        foreach (var name in new[] { "Bulk A", "Bulk B", "Bulk C" })
            await SendAsync(setup.Provider, "POST", $"{setup.Company}/accounts", new { displayName = name, type = "Prospect" });

        Assert.Equal(1, await setup.DispatchAsync());
        var item = Assert.Single(setup.Receiver.Notifications).Body.GetProperty("value").EnumerateArray().Single();
        Assert.Equal("collection", item.GetProperty("changeType").GetString());
        Assert.Equal($"{Route}/{setup.Company}/accounts", item.GetProperty("resource").GetString());
    }

    [Fact]
    public async Task A_failing_receiver_is_retried_and_disabled_after_36_hours_and_a_renewal_reactivates_it()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        var created = await SubscribeAsync(setup);
        var id = created.Json.GetProperty("subscriptionId").GetString()!;
        setup.Receiver.NotificationStatus = HttpStatusCode.InternalServerError;
        await SendAsync(setup.Provider, "POST", $"{setup.Company}/accounts", new { displayName = "Retry Co", type = "Prospect" });

        Assert.Equal(0, await setup.DispatchAsync());
        var failing = await SubscriptionAsync(setup, id);
        Assert.Equal(1, failing.Attempts);
        Assert.Contains("500", failing.LastError);
        Assert.Equal(setup.Clock.GetUtcNow().AddSeconds(30), failing.NextAttemptAt);
        // Antes de la espera no se vuelve a intentar.
        Assert.Equal(0, await setup.DispatchAsync());
        Assert.Single(setup.Receiver.Notifications);

        // Sigue fallando durante más de 36 horas: se desactiva.
        for (var i = 0; i < 40; i++)
        {
            setup.Clock.Advance(TimeSpan.FromHours(1));
            await setup.DispatchAsync();
        }
        var disabled = await SubscriptionAsync(setup, id);
        Assert.Equal(ApiSubscriptionStatus.Disabled, disabled.Status);
        var tries = setup.Receiver.Notifications.Count;
        setup.Clock.Advance(TimeSpan.FromHours(1));
        await setup.DispatchAsync();
        Assert.Equal(tries, setup.Receiver.Notifications.Count);

        // Renovar la reactiva (el receptor acaba de responder al handshake).
        setup.Receiver.NotificationStatus = HttpStatusCode.OK;
        var renewed = await SubscriptionsAsync(setup, "PATCH", $"subscriptions('{id}')", new { }, ifMatch: "*");
        Assert.Equal(200, renewed.Status);
        Assert.Equal(ApiSubscriptionStatus.Active, (await SubscriptionAsync(setup, id)).Status);
    }

    [Fact]
    public async Task Pages_can_opt_out_and_every_entity_publishes_its_last_modified_date_time()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        var account = (await SendAsync(setup.Provider, "GET", $"{setup.Company}/accounts?$top=1&$orderby=lastModifiedDateTime desc")).Json.GetProperty("value")[0];
        Assert.True(account.TryGetProperty("lastModifiedDateTime", out _));
        var contact = (await SendAsync(setup.Provider, "GET", $"{setup.Company}/contacts?$top=1")).Json.GetProperty("value")[0];
        var stamp = contact.GetProperty("lastModifiedDateTime").GetDateTimeOffset();
        var since = await SendAsync(setup.Provider, "GET", $"{setup.Company}/contacts?$filter=lastModifiedDateTime ge {stamp.UtcDateTime:yyyy-MM-ddTHH:mm:ss.fffffffZ}&$count=true");
        Assert.Equal(200, since.Status);
        Assert.True(since.Json.GetProperty("@odata.count").GetInt32() >= 1);
        Assert.Contains("<Property Name=\"lastModifiedDateTime\"", (await SendAsync(setup.Provider, "GET", "$metadata")).Text);
    }

    private static async Task<int> ChangesAsync(Setup setup)
    {
        await using var scope = setup.Provider.CreateAsyncScope();
        var registry = scope.ServiceProvider.GetRequiredService<EnvironmentRegistry>();
        scope.ServiceProvider.GetRequiredService<EnvironmentAccessor>().Use(registry.Find("production")!, company: null);
        await using var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
        return await context.Set<ApiChange>().CountAsync();
    }

    private static async Task<ApiSubscription> SubscriptionAsync(Setup setup, string id)
    {
        await using var scope = setup.Provider.CreateAsyncScope();
        var registry = scope.ServiceProvider.GetRequiredService<EnvironmentRegistry>();
        scope.ServiceProvider.GetRequiredService<EnvironmentAccessor>().Use(registry.Find("production")!, company: null);
        await using var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
        return await context.Set<ApiSubscription>().AsNoTracking().SingleAsync(s => s.SubscriptionId == id);
    }
}
