using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Http;
using DotFoundry.Runtime.Api.Webhooks;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Http;

/// <summary>
/// Outbound calls from extensions, section <c>DotFoundry:Outbound</c> (in a deployment, <c>DotFoundry__Outbound__*</c>).
/// </summary>
public sealed class OutboundOptions
{
    public const string Section = "DotFoundry:Outbound";

    /// <summary>The name of the platform <see cref="HttpClient"/> the calls go through.</summary>
    public const string HttpClientName = "dotfoundry-outbound";

    /// <summary>Maximum duration of a call (30 s).</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Maximum response size read into memory (10 MB).</summary>
    public long MaxResponseBytes { get; set; } = 10 * 1024 * 1024;

    /// <summary>
    /// Whether destinations on private, loopback or link-local networks are allowed (default no). For a service on the same
    /// network as the server; as with webhooks, this is the instance operator's decision.
    /// </summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>Whether <c>http://</c> is allowed (tests only; default no).</summary>
    public bool AllowHttp { get; set; }
}

/// <summary>Outbound call error codes.</summary>
public static class OutboundErrors
{
    /// <summary>A call without HTTPS, with credentials in the address, or to a blocked address.</summary>
    public const string Denied = "DF0126";
}

/// <summary>
/// The platform's <see cref="IOutboundHttp"/>: an <see cref="HttpClient"/> over the shared handler (no cookies, at most
/// five redirects, every connection refused if the name resolves to a private address) fronted by
/// <see cref="OutboundRequestHandler"/>, which checks the scheme and literal addresses and logs each call.
/// </summary>
public sealed class OutboundHttpService(IHttpMessageHandlerFactory handlers, OutboundOptions options, ILogger<OutboundHttpService> logger) : IOutboundHttp
{
    public HttpClient CreateClient()
        // The inner handler belongs to the factory's pool: it must not be disposed with the client.
        => new(CreateHandler(), disposeHandler: false) { Timeout = options.Timeout, MaxResponseContentBufferSize = options.MaxResponseBytes };

    /// <summary>The checking handler over the shared one, for clients built elsewhere (the extensions' <c>IHttpClientFactory</c>). Never dispose it.</summary>
    public HttpMessageHandler CreateHandler()
        => new OutboundRequestHandler(options, logger) { InnerHandler = handlers.CreateHandler(OutboundOptions.HttpClientName) };

    public OutboundOptions Options => options;
}

/// <summary>Checks each request (HTTPS, no credentials, no private address literal) and logs it with its outcome and duration.</summary>
public sealed class OutboundRequestHandler(OutboundOptions options, ILogger logger) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri ?? throw Denied(T("The request has no address."));
        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && options.AllowHttp))
            throw Denied(T("Calls to external services must use https ({0}).", uri.Host));
        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw Denied(T("The address cannot carry a user name or password."));
        if (IPAddress.TryParse(uri.IdnHost, out var literal) && !options.AllowPrivateNetworks && WebhookAddresses.IsPrivate(literal))
            throw Denied(T("{0} is a private address; extensions cannot call it.", uri.IdnHost));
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
    /// <summary>The extensions' <see cref="IOutboundHttp"/> and its shared handler, with the same SSRF defense as webhooks.</summary>
    public static IServiceCollection AddDotFoundryOutboundHttp(this IServiceCollection services, OutboundOptions options)
    {
        services.AddSingleton(options);
        services.AddScoped<IOutboundHttp, OutboundHttpService>();
        services.AddHttpClient(OutboundOptions.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                // Safe to follow: every connection, redirected ones included, goes through the address check below,
                // and the handler never follows a redirect from https to http.
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5,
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
