using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;

namespace DotFoundry.Runtime.Api.Webhooks;

/// <summary>
/// Las suscripciones a cambios de la API (webhooks), sección <c>DotFoundry:Api:Webhooks</c> (en un despliegue,
/// <c>DotFoundry__Api__Webhooks__*</c>). Los valores por defecto son los habituales en este tipo de suscripciones.
/// </summary>
public sealed class WebhookOptions
{
    public const string Section = "DotFoundry:Api:Webhooks";
    /// <summary>El nombre del <see cref="HttpClient"/> con el que se llama a los receptores.</summary>
    public const string HttpClientName = "dotfoundry-webhooks";

    /// <summary>Cada cuánto se recogen los cambios y se avisa (30 s).</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Cuánto dura una suscripción hasta que el cliente la renueva (3 días).</summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromDays(3);

    /// <summary>Cuánto espera la plataforma a que el receptor devuelva el <c>validationToken</c> (5 s).</summary>
    public TimeSpan HandshakeTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Cuánto espera a que el receptor acepte un aviso (10 s).</summary>
    public TimeSpan NotificationTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Tras cuánto tiempo fallando sin interrupción se desactiva la suscripción (36 h).</summary>
    public TimeSpan DisableAfter { get; set; } = TimeSpan.FromHours(36);

    /// <summary>Más cambios que estos para una suscripción en un aviso se mandan como uno solo de tipo <c>collection</c>.</summary>
    public int MaxChanges { get; set; } = 1000;

    /// <summary>Avisos que se envían a la vez en un entorno.</summary>
    public int Parallelism { get; set; } = 4;

    /// <summary>
    /// Si se admiten receptores en redes privadas, de <i>loopback</i> o de enlace local (por defecto no: un cliente no puede
    /// hacer que la plataforma llame a sus propios servicios internos). Para un ERP en la misma red que el servidor.
    /// </summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>Si se admiten receptores <c>http://</c> (por defecto solo <c>https://</c>; en desarrollo, ambos).</summary>
    public bool AllowHttp { get; set; }
}

/// <summary>Los servicios de los webhooks de la API.</summary>
public static class WebhookServiceCollectionExtensions
{
    /// <summary>
    /// Suscripciones, registro de cambios y, con <paramref name="dispatch"/>, el servicio de fondo que envía los avisos (el host;
    /// las pruebas lo llaman a mano con <see cref="WebhookDispatcher.RunOnceAsync"/>).
    /// </summary>
    public static IServiceCollection AddDotFoundryWebhooks(this IServiceCollection services, WebhookOptions options, bool dispatch)
    {
        services.AddSingleton(options);
        services.AddSingleton<ApiChangeRecorder>();
        services.AddScoped<SubscriptionService>();
        services.AddSingleton<WebhookDispatcher>();
        if (dispatch) services.AddHostedService(provider => provider.GetRequiredService<WebhookDispatcher>());
        services.AddTableSource<ApiSubscription, ApiSubscriptionSource>();
        services.AddWebhookHttpClient(options);
        return services;
    }
}

/// <summary>Comprueba a dónde puede llamar la plataforma: la defensa contra SSRF de los webhooks.</summary>
public static class WebhookAddresses
{
    /// <summary>El error de una URL de receptor que no se admite, o null si vale (sin mirar aún a qué direcciones resuelve).</summary>
    public static string? Problem(string? url, WebhookOptions options)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            return "notificationUrl must be an absolute https URL.";
        if (uri.Scheme == "http" && !options.AllowHttp)
            return "notificationUrl must use https.";
        if (!string.IsNullOrEmpty(uri.UserInfo))
            return "notificationUrl cannot carry a user name or password.";
        if (url!.Length > 2048)
            return "notificationUrl is longer than 2048 characters.";
        if (!options.AllowPrivateNetworks && IPAddress.TryParse(uri.IdnHost, out var address) && IsPrivate(address))
            return "notificationUrl points to a private, loopback or link-local address.";
        return null;
    }

    /// <summary>Si una dirección es de una red privada, de <i>loopback</i>, de enlace local, sin especificar o de multidifusión.</summary>
    public static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.Broadcast))
            return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast || address.IsIPv6UniqueLocal || address.IsIPv6Teredo)
                return true;
            // Direcciones IPv6 que llevan dentro una IPv4 (03/12/2026, auditoría S-08): NAT64 (64:ff9b::/96) y 6to4 (2002::/16)
            // se juzgan por la IPv4 que esconden, para que no sirvan de atajo hacia una red privada.
            var v6 = address.GetAddressBytes();
            if (v6[0] == 0x00 && v6[1] == 0x64 && v6[2] == 0xff && v6[3] == 0x9b && v6.AsSpan(4, 8).IndexOfAnyExcept((byte)0) < 0)
                return IsPrivate(new IPAddress(v6.AsSpan(12, 4)));
            if (v6[0] == 0x20 && v6[1] == 0x02)
                return IsPrivate(new IPAddress(v6.AsSpan(2, 4)));
            return false;
        }
        var b = address.GetAddressBytes();
        return b[0] switch
        {
            0 or 10 or 127 => true,
            100 => b[1] >= 64 && b[1] <= 127,          // 100.64.0.0/10, NAT del operador
            169 => b[1] == 254,                         // enlace local (también los metadatos de las nubes)
            172 => b[1] >= 16 && b[1] <= 31,
            192 => b[1] == 168 || (b[1] == 0 && b[2] is 0 or 2), // 192.168/16, 192.0.0/24, 192.0.2/24
            198 => b[1] is 18 or 19,                    // 198.18.0.0/15, pruebas de rendimiento
            >= 224 => true,                             // multidifusión y reservadas
            _ => false,
        };
    }

    /// <summary>
    /// El <see cref="HttpClient"/> de los webhooks: sin redirecciones ni cookies, y la conexión se rechaza si el nombre resuelve
    /// a una dirección privada (también si cambia entre la comprobación y la llamada, el <i>DNS rebinding</i>).
    /// </summary>
    public static IHttpClientBuilder AddWebhookHttpClient(this IServiceCollection services, WebhookOptions options)
        => services.AddHttpClient(WebhookOptions.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                ConnectTimeout = TimeSpan.FromSeconds(5),
                ConnectCallback = async (context, cancellationToken) =>
                {
                    var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken);
                    if (!options.AllowPrivateNetworks && addresses.Any(IsPrivate))
                        throw new HttpRequestException($"{context.DnsEndPoint.Host} resolves to a private address; webhooks cannot call it.");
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
}
