using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Http;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Api.Webhooks;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Http;

/// <summary>
/// Las llamadas salientes de las extensiones, sección <c>DotFoundry:Outbound</c> (en un despliegue, <c>DotFoundry__Outbound__*</c>;
/// 03/12/2026, punto 3.4 del repaso).
/// </summary>
public sealed class OutboundOptions
{
    public const string Section = "DotFoundry:Outbound";

    /// <summary>El nombre del <see cref="HttpClient"/> de la plataforma por el que salen.</summary>
    public const string HttpClientName = "dotfoundry-outbound";

    /// <summary>Tiempo máximo de una llamada (30 s).</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Tamaño máximo de la respuesta que se lee en memoria (10 MB).</summary>
    public long MaxResponseBytes { get; set; } = 10 * 1024 * 1024;

    /// <summary>
    /// Si se admiten destinos en redes privadas, de <i>loopback</i> o de enlace local (por defecto no). Para un servicio de la
    /// misma red que el servidor; como en los webhooks, es una decisión del operador de la instancia.
    /// </summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>Si se admite <c>http://</c> (solo pruebas; por defecto no).</summary>
    public bool AllowHttp { get; set; }
}

/// <summary>Códigos de las llamadas salientes.</summary>
public static class OutboundErrors
{
    /// <summary>Una llamada a un host que no declara ninguna extensión instalada, sin HTTPS o a una dirección bloqueada.</summary>
    public const string Denied = "DF0126";
}

/// <summary>
/// <see cref="IOutboundHttp"/> de la plataforma: un <see cref="HttpClient"/> sobre el manejador común (sin redirecciones ni
/// cookies, conexión rechazada si el nombre resuelve a una dirección privada) con <see cref="OutboundHostHandler"/> delante,
/// que solo deja salir a los hosts que declaran las extensiones instaladas con <see cref="OutboundHostAttribute"/>.
/// </summary>
public sealed class OutboundHttpService(IHttpMessageHandlerFactory handlers, IMetadataModelProvider models, OutboundOptions options, ILogger<OutboundHttpService> logger) : IOutboundHttp
{
    public HttpClient CreateClient()
    {
        var handler = new OutboundHostHandler(OutboundHosts.Of(models.Current), options, logger) { InnerHandler = handlers.CreateHandler(OutboundOptions.HttpClientName) };
        // El manejador interno es del grupo de la fábrica: no se desecha con el cliente.
        return new HttpClient(handler, disposeHandler: false) { Timeout = options.Timeout, MaxResponseContentBufferSize = options.MaxResponseBytes };
    }
}

/// <summary>Los hosts que declaran las extensiones de un modelo, y la regla de cómo se escribe uno.</summary>
public static class OutboundHosts
{
    private static readonly ConditionalWeakTable<MetadataModel, IReadOnlyList<string>> Cache = new();

    /// <summary>Los hosts declarados por las extensiones del modelo (en minúsculas; <c>*.x</c> para subdominios).</summary>
    public static IReadOnlyList<string> Of(MetadataModel model) => Cache.GetValue(model, m =>
        [.. m.Extensions.SelectMany(e => Declared(e.Assembly)).Distinct(StringComparer.Ordinal)]);

    /// <summary>Lo que declara un ensamblado con <see cref="OutboundHostAttribute"/>.</summary>
    public static IEnumerable<string> Declared(Assembly assembly)
        => assembly.GetCustomAttributes<OutboundHostAttribute>().Select(a => a.Host.Trim().ToLowerInvariant());

    /// <summary>Si es un host válido: letras, dígitos, guiones y puntos, con un <c>*.</c> delante como mucho.</summary>
    public static bool IsValid(string host) => MetadataCompiler.IsValidOutboundHost(host);

    /// <summary>Si <paramref name="host"/> está entre los declarados (exacto o subdominio de un <c>*.x</c>).</summary>
    public static bool Allows(IReadOnlyList<string> declared, string host)
    {
        host = host.ToLowerInvariant();
        return declared.Any(d => d.StartsWith("*.", StringComparison.Ordinal) ? host.EndsWith(d[1..], StringComparison.Ordinal) : host == d);
    }

    private sealed class ConditionalWeakTable<TKey, TValue> where TKey : class where TValue : class
    {
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<TKey, TValue> _table = new();
        public TValue GetValue(TKey key, Func<TKey, TValue> create) => _table.GetValue(key, k => create(k));
    }
}

/// <summary>Comprueba cada petición (host declarado, HTTPS) y la deja en el registro con su resultado y su duración.</summary>
public sealed class OutboundHostHandler(IReadOnlyList<string> declared, OutboundOptions options, ILogger logger) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri ?? throw Denied(T("The request has no address."));
        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && options.AllowHttp))
            throw Denied(T("Calls to external services must use https ({0}).", uri.Host));
        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw Denied(T("The address cannot carry a user name or password."));
        if (IPAddress.TryParse(uri.IdnHost, out var literal) ? !options.AllowPrivateNetworks && WebhookAddresses.IsPrivate(literal) || !OutboundHosts.Allows(declared, uri.IdnHost) : !OutboundHosts.Allows(declared, uri.IdnHost))
            throw Denied(T("No installed extension declares the host {0} with [assembly: OutboundHost].", uri.IdnHost));
        var watch = Stopwatch.StartNew();
        try
        {
            var response = await base.SendAsync(request, cancellationToken);
            logger.LogInformation("Outbound {Method} {Host}{Path} -> {Status} in {Elapsed} ms.", request.Method, uri.IdnHost, uri.AbsolutePath, (int)response.StatusCode, watch.ElapsedMilliseconds);
            return response;
        }
        catch (Exception e) when (e is not OutboundRequestDeniedException)
        {
            logger.LogWarning("Outbound {Method} {Host}{Path} failed after {Elapsed} ms: {Error}", request.Method, uri.IdnHost, uri.AbsolutePath, watch.ElapsedMilliseconds, e.Message);
            if (e is HttpRequestException { InnerException: OutboundRequestDeniedException denied }) throw denied;
            throw;
        }
    }

    private static OutboundRequestDeniedException Denied(string message) => new($"{message} ({OutboundErrors.Denied})");
}

public static class OutboundHttpServiceCollectionExtensions
{
    /// <summary>El <see cref="IOutboundHttp"/> de las extensiones y su manejador común, con la misma defensa contra SSRF que los webhooks.</summary>
    public static IServiceCollection AddDotFoundryOutboundHttp(this IServiceCollection services, OutboundOptions options)
    {
        services.AddSingleton(options);
        services.AddScoped<IOutboundHttp, OutboundHttpService>();
        services.AddHttpClient(OutboundOptions.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                ConnectTimeout = TimeSpan.FromSeconds(10),
                ConnectCallback = async (context, cancellationToken) =>
                {
                    var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken);
                    if (!options.AllowPrivateNetworks && addresses.Any(WebhookAddresses.IsPrivate))
                        throw new OutboundRequestDeniedException($"{T("{0} resolves to a private address; extensions cannot call it.", context.DnsEndPoint.Host)} ({OutboundErrors.Denied})");
                    var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancellationToken);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                },
            });
        return services;
    }
}
