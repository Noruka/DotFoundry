using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Runtime.Api.Webhooks;

namespace DotFoundry.Runtime.Extensions.Gallery;

/// <summary>
/// Las galerías de extensiones, sección <c>DotFoundry:PackageFeeds</c> (en un despliegue, <c>DotFoundry__PackageFeeds__*</c>).
/// Las galerías en sí no se configuran aquí: son filas del plano de control que se administran en <c>/admin/package-feeds</c>.
/// </summary>
public sealed class PackageFeedOptions
{
    public const string Section = "DotFoundry:PackageFeeds";

    /// <summary>
    /// Si se admiten galerías en redes privadas, de <i>loopback</i> o de enlace local (por defecto no: quien administra una
    /// organización no puede hacer que la plataforma llame a sus servicios internos). Para un servidor de paquetes en la misma
    /// red que la plataforma, o si la salida a Internet pasa por un proxy interno.
    /// </summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>Si se admiten galerías <c>http://</c> (por defecto solo <c>https://</c>; en desarrollo, ambas).</summary>
    public bool AllowHttp { get; set; }

    /// <summary>Cuánto se guarda en memoria lo leído de una galería (lista de paquetes y versiones). «Refresh» lo descarta.</summary>
    public TimeSpan CacheLifetime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Cuántos resultados de la búsqueda de una galería se examinan como mucho para listar extensiones.</summary>
    public int MaxSearchResults { get; set; } = 300;

    /// <summary>Cuánto espera la plataforma cada respuesta de una galería.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>La hora (UTC) de la comprobación diaria de actualizaciones de las extensiones instaladas desde una galería.</summary>
    public int UpdateCheckHourUtc { get; set; } = 5;
}

/// <summary>Códigos de error de las galerías de extensiones (03/12/2026). No son del compilador de metadatos.</summary>
public static class PackageFeedErrors
{
    /// <summary>La dirección no es un índice de servicios NuGet v3 (o le faltan los servicios de registro o de descarga).</summary>
    public const string NotNuGetV3 = "DF0370";

    /// <summary>La galería no responde, tarda demasiado o devuelve un error.</summary>
    public const string Unreachable = "DF0371";

    /// <summary>La galería pide credenciales o rechaza las que tiene (401 o 403).</summary>
    public const string Unauthorized = "DF0372";

    /// <summary>El paquete o la versión no están en la galería.</summary>
    public const string PackageNotFound = "DF0373";

    /// <summary>El paquete no depende de DotFoundry.Sdk (no es una extensión) o pide una versión del SDK que esta plataforma no tiene.</summary>
    public const string IncompatibleSdk = "DF0374";

    /// <summary>La galería no existe, está desactivada o no es de la organización del entorno.</summary>
    public const string FeedNotAvailable = "DF0375";

    /// <summary>Los datos de la galería no valen: nombre, dirección (no https, red privada, con credenciales dentro) u organización.</summary>
    public const string InvalidFeed = "DF0376";

    /// <summary>La contraseña guardada de la galería no se puede descifrar (se perdieron las claves de Data Protection): hay que volver a escribirla.</summary>
    public const string SecretUnreadable = "DF0377";
}

/// <summary>Los servicios de las galerías de extensiones.</summary>
public static class ExtensionGalleryServiceCollectionExtensions
{
    /// <summary>
    /// Galerías del plano de control, cliente NuGet, la galería de cada entorno y los orígenes de sus páginas. Las contraseñas
    /// se cifran con Data Protection (el host fija dónde se guardan las claves).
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

/// <summary>Comprueba a dónde puede llamar la plataforma al leer una galería (la misma defensa que los webhooks).</summary>
public static class PackageFeedAddresses
{
    /// <summary>El problema de la dirección de una galería, en inglés (clave de traducción), o null si vale.</summary>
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
    /// El <see cref="HttpClient"/> de las galerías: descomprime, sigue redirecciones (la descarga de Azure DevOps redirige al
    /// almacenamiento; .NET no reenvía la autorización) y rechaza la conexión si el nombre resuelve a una dirección privada.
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
