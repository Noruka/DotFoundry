using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Runtime.Api.Webhooks;

namespace DotFoundry.Runtime.Extensions.Gallery;

/// <summary>
/// Extension galleries, section <c>DotFoundry:PackageFeeds</c> (in a deployment, <c>DotFoundry__PackageFeeds__*</c>).
/// The galleries themselves are not configured here: they are control plane rows managed in <c>/admin/package-feeds</c>.
/// </summary>
public sealed class PackageFeedOptions
{
    public const string Section = "DotFoundry:PackageFeeds";

    /// <summary>
    /// Whether galleries on private, loopback or link-local networks are allowed (default no: an organization administrator
    /// must not be able to make the platform call its internal services). Enable it for a package server on the same network
    /// as the platform, or when Internet egress goes through an internal proxy.
    /// </summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>Whether <c>http://</c> galleries are allowed (default only <c>https://</c>; both in development).</summary>
    public bool AllowHttp { get; set; }

    /// <summary>How long what was read from a gallery (package list and versions) stays cached. "Refresh" discards it.</summary>
    public TimeSpan CacheLifetime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>The maximum number of a gallery's search results examined to list extensions.</summary>
    public int MaxSearchResults { get; set; } = 300;

    /// <summary>How long the platform waits for each gallery response.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The hour (UTC) of the daily update check for extensions installed from a gallery.</summary>
    public int UpdateCheckHourUtc { get; set; } = 5;
}

/// <summary>Extension gallery error codes. They do not belong to the metadata compiler.</summary>
public static class PackageFeedErrors
{
    /// <summary>The address is not a NuGet v3 service index (or lacks the registration or download services).</summary>
    public const string NotNuGetV3 = "DF0370";

    /// <summary>The gallery does not respond, times out or returns an error.</summary>
    public const string Unreachable = "DF0371";

    /// <summary>The gallery requires credentials or rejects the ones it has (401 or 403).</summary>
    public const string Unauthorized = "DF0372";

    /// <summary>The package or version is not in the gallery.</summary>
    public const string PackageNotFound = "DF0373";

    /// <summary>The package does not depend on DotFoundry.Sdk (it is not an extension) or requires an SDK version this platform lacks.</summary>
    public const string IncompatibleSdk = "DF0374";

    /// <summary>The gallery does not exist, is disabled or does not belong to the environment's organization.</summary>
    public const string FeedNotAvailable = "DF0375";

    /// <summary>Invalid gallery data: name, address (not https, private network, embedded credentials) or organization.</summary>
    public const string InvalidFeed = "DF0376";

    /// <summary>The gallery's stored password cannot be decrypted (the Data Protection keys were lost): it must be entered again.</summary>
    public const string SecretUnreadable = "DF0377";
}

/// <summary>Extension gallery services.</summary>
public static class ExtensionGalleryServiceCollectionExtensions
{
    /// <summary>
    /// Control plane galleries, the NuGet client, each environment's gallery and its page sources. Passwords are encrypted
    /// with Data Protection (the host decides where the keys are stored).
    /// </summary>
    public static IServiceCollection AddDotFoundryExtensionGallery(this IServiceCollection services, PackageFeedOptions options)
    {
        services.AddSingleton(options);
        services.AddPackageFeedHttpClient(options);
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton(services, PlatformSdkVersion.Current);
        services.AddDataProtection();
        services.AddSingleton<NuGetFeedClient>();
        services.AddSingleton<GalleryCache>();
        services.AddScoped<PackageFeedService>();
        services.AddScoped<ExtensionGalleryService>();
        services.AddScoped<GalleryUpdateJob>();
        services.AddTableSource<Platform.PlatformPackageFeed, Platform.PlatformPackageFeedSource>();
        services.AddTableSource<Platform.GalleryPackage, Platform.GalleryPackageSource>();
        services.AddTableSource<Platform.GalleryPackageVersion, Platform.GalleryPackageVersionSource>();
        return services;
    }
}

/// <summary>Checks where the platform may call when reading a gallery (the same defense as webhooks).</summary>
public static class PackageFeedAddresses
{
    /// <summary>The problem with a gallery address, in English (a translation key), or null if valid.</summary>
    public static string? Problem(string? url, PackageFeedOptions options)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            return "The address must be the absolute https URL of a NuGet v3 service index (it usually ends in /v3/index.json).";
        if (uri.Scheme == "http" && !options.AllowHttp)
            return "The address must use https.";
        if (!string.IsNullOrEmpty(uri.UserInfo))
            return "The address cannot carry a user name or password: write them in their own fields.";
        if (!options.AllowPrivateNetworks && IPAddress.TryParse(uri.IdnHost, out var address) && WebhookAddresses.IsPrivate(address))
            return "The address points to a private, loopback or link-local network.";
        return null;
    }

    /// <summary>
    /// The galleries' <see cref="HttpClient"/>: decompresses, follows redirects (Azure DevOps downloads redirect to storage;
    /// .NET does not forward the authorization) and refuses the connection if the name resolves to a private address.
    /// </summary>
    public static IHttpClientBuilder AddPackageFeedHttpClient(this IServiceCollection services, PackageFeedOptions options)
        => services.AddHttpClient(NuGetFeedClient.HttpClientName, client =>
            {
                client.Timeout = options.Timeout;
                client.DefaultRequestHeaders.UserAgent.ParseAdd("DotFoundry-PackageFeeds/1.0");
                client.DefaultRequestHeaders.Accept.ParseAdd("application/json, application/octet-stream, */*");
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                // A proxy from HTTP(S)_PROXY would make the address check below judge the proxy instead of the destination,
                // so it is only used when private networks are allowed anyway.
                UseProxy = options.AllowPrivateNetworks,
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5,
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.All,
                ConnectTimeout = TimeSpan.FromSeconds(10),
                ConnectCallback = async (context, cancellationToken) =>
                {
                    var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken);
                    if (!options.AllowPrivateNetworks && addresses.Any(WebhookAddresses.IsPrivate))
                        throw new HttpRequestException($"{context.DnsEndPoint.Host} resolves to a private address; package feeds cannot call it.");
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
