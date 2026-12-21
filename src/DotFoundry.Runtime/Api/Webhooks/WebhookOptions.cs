using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;

namespace DotFoundry.Runtime.Api.Webhooks;

/// <summary>
/// API change subscriptions (webhooks), section <c>DotFoundry:Api:Webhooks</c> (in a deployment,
/// <c>DotFoundry__Api__Webhooks__*</c>). The defaults are the usual ones for this kind of subscription.
/// </summary>
public sealed class WebhookOptions
{
    public const string Section = "DotFoundry:Api:Webhooks";
    /// <summary>The name of the <see cref="HttpClient"/> used to call receivers.</summary>
    public const string HttpClientName = "dotfoundry-webhooks";

    /// <summary>How often changes are collected and notified (30 s).</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a subscription lasts until the client renews it (3 days).</summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromDays(3);

    /// <summary>How long the platform waits for the receiver to return the <c>validationToken</c> (5 s).</summary>
    public TimeSpan HandshakeTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long it waits for the receiver to accept a notification (10 s).</summary>
    public TimeSpan NotificationTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>After how long of continuous failure the subscription is disabled (36 h).</summary>
    public TimeSpan DisableAfter { get; set; } = TimeSpan.FromHours(36);

    /// <summary>More changes than this for one subscription in a notification are sent as a single <c>collection</c>.</summary>
    public int MaxChanges { get; set; } = 1000;

    /// <summary>Notifications sent concurrently in an environment.</summary>
    public int Parallelism { get; set; } = 4;

    /// <summary>
    /// Whether receivers on private, <i>loopback</i> or link-local networks are allowed (false by default: a client must not
    /// make the platform call its own internal services). For an ERP on the same network as the server.
    /// </summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>Whether <c>http://</c> receivers are allowed (by default only <c>https://</c>; both in development).</summary>
    public bool AllowHttp { get; set; }
}

/// <summary>API webhook services.</summary>
public static class WebhookServiceCollectionExtensions
{
    /// <summary>
    /// Subscriptions, change recording and, with <paramref name="dispatch"/>, the background service that sends notifications
    /// (the host; tests call <see cref="WebhookDispatcher.RunOnceAsync"/> by hand).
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

/// <summary>Checks where the platform may call: the webhooks' SSRF defense.</summary>
public static class WebhookAddresses
{
    /// <summary>The error for a receiver URL that is not allowed, or null if valid (without yet checking what addresses it resolves to).</summary>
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

    /// <summary>Whether an address is private, <i>loopback</i>, link-local, unspecified or multicast.</summary>
    public static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.Broadcast))
            return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast || address.IsIPv6UniqueLocal || address.IsIPv6Teredo)
                return true;
            // IPv6 addresses that embed an IPv4 one: NAT64 (64:ff9b::/96) and 6to4 (2002::/16) are judged by the IPv4 they hide, so
            // they cannot be used as a shortcut to a private network.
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
            100 => b[1] >= 64 && b[1] <= 127,          // 100.64.0.0/10, carrier-grade NAT
            169 => b[1] == 254,                         // link-local (including cloud metadata endpoints)
            172 => b[1] >= 16 && b[1] <= 31,
            192 => b[1] == 168 || (b[1] == 0 && b[2] is 0 or 2), // 192.168/16, 192.0.0/24, 192.0.2/24
            198 => b[1] is 18 or 19,                    // 198.18.0.0/15, benchmarking
            >= 224 => true,                             // multicast and reserved
            _ => false,
        };
    }

    /// <summary>
    /// The webhooks' <see cref="HttpClient"/>: no redirects or cookies, and the connection is refused if the name resolves to
    /// a private address (also if it changes between the check and the call, <i>DNS rebinding</i>).
    /// </summary>
    public static IHttpClientBuilder AddWebhookHttpClient(this IServiceCollection services, WebhookOptions options)
        => services.AddHttpClient(WebhookOptions.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                // A proxy from HTTP(S)_PROXY would make the address check below judge the proxy instead of the destination.
                UseProxy = false,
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
