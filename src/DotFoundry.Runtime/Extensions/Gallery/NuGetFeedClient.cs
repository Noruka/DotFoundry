using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using NuGet.Versioning;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Extensions.Gallery;

/// <summary>Cómo se llega a una galería: el índice de servicios v3 y, si es privada, usuario y contraseña (o token) en claro.</summary>
public sealed record FeedConnection(string Url, string? UserName = null, string? Password = null)
{
    public bool HasCredentials => !string.IsNullOrEmpty(Password);
}

/// <summary>Un paquete encontrado al buscar en una galería (lo que devuelve <c>SearchQueryService</c>).</summary>
public sealed record FeedSearchResult(string Id, string Version, string? Title, string? Description, string? Authors, long? TotalDownloads, string? ProjectUrl, string? Tags);

/// <summary>Una dependencia de un grupo de dependencias del paquete, con su rango tal como lo publica NuGet (<c>[1.0.0, )</c>).</summary>
public sealed record FeedDependency(string Id, string? Range);

/// <summary>Las dependencias de un paquete para un marco (<c>net10.0</c>); sin marco, para todos.</summary>
public sealed record FeedDependencyGroup(string? TargetFramework, IReadOnlyList<FeedDependency> Dependencies);

/// <summary>Una versión publicada de un paquete, con sus dependencias (de <c>RegistrationsBaseUrl</c>).</summary>
public sealed record FeedPackageVersion(string Id, NuGetVersion Version, bool Listed, DateTimeOffset? Published, string? Description, string? Authors,
    IReadOnlyList<FeedDependencyGroup> DependencyGroups);

/// <summary>Una galería que no responde, pide credenciales que no tenemos o no es un feed NuGet v3. El mensaje lleva el código DF.</summary>
public sealed class PackageFeedException(string code, string message) : Exception($"{message} ({code})")
{
    public string Code { get; } = code;
}

/// <summary>
/// Cliente mínimo del protocolo NuGet v3 (03/12/2026): índice de servicios, búsqueda, registro (versiones con dependencias) y
/// descarga del <c>.nupkg</c>. Lo habla con <see cref="HttpClient"/> para controlar las credenciales de cada petición: van
/// como autenticación básica solo a direcciones del mismo servidor que el índice (un token de Azure DevOps no sale hacia otro
/// dominio, y .NET lo quita en una redirección). Vale para nuget.org, Azure DevOps Artifacts, GitHub Packages y cualquier
/// servidor v3. Singleton: guarda el índice de cada galería unos minutos.
/// </summary>
public sealed class NuGetFeedClient(IHttpClientFactory http, TimeProvider time)
{
    /// <summary>El nombre del cliente HTTP con nombre (descompresión gzip, tiempo de espera).</summary>
    public const string HttpClientName = "DotFoundry.PackageFeeds";

    /// <summary>Cuánto se guarda el índice de servicios de una galería.</summary>
    public static readonly TimeSpan IndexLifetime = TimeSpan.FromMinutes(30);

    private readonly ConcurrentDictionary<string, (FeedEndpoints Endpoints, DateTimeOffset At)> _indexes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Las direcciones de los servicios que usa la plataforma.</summary>
    public sealed record FeedEndpoints(string? Search, string Registrations, string PackageBase);

    /// <summary>Lee el índice de servicios (o lo toma de la memoria). Comprueba de paso que se llega y que las credenciales valen.</summary>
    public async Task<FeedEndpoints> EndpointsAsync(FeedConnection feed, CancellationToken cancellationToken = default)
    {
        var key = feed.Url + "\u001f" + feed.UserName + "\u001f" + feed.Password?.GetHashCode();
        if (_indexes.TryGetValue(key, out var cached) && time.GetUtcNow() - cached.At < IndexLifetime)
            return cached.Endpoints;
        using var document = await GetJsonAsync(feed, feed.Url, cancellationToken)
            ?? throw new PackageFeedException(PackageFeedErrors.NotNuGetV3, T("{0} is not a NuGet v3 service index.", feed.Url));
        var resources = new List<(string Type, string Id)>();
        if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("resources", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var resource in list.EnumerateArray())
                if (String(resource, "@id") is { } id && resource.TryGetProperty("@type", out var type))
                    foreach (var name in type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Select(t => t.GetString()) : [type.GetString()])
                        if (name is not null) resources.Add((name, id));
        string? First(params string[] types) => types.Select(t => resources.FirstOrDefault(r => r.Type == t).Id).FirstOrDefault(id => id is not null);
        var registrations = First("RegistrationsBaseUrl/3.6.0", "RegistrationsBaseUrl/3.4.0", "RegistrationsBaseUrl/Versioned", "RegistrationsBaseUrl");
        var packageBase = First("PackageBaseAddress/3.0.0");
        if (registrations is null || packageBase is null)
            throw new PackageFeedException(PackageFeedErrors.NotNuGetV3, T("{0} is not a NuGet v3 service index: it has no registrations or package download service.", feed.Url));
        var endpoints = new FeedEndpoints(First("SearchQueryService/3.5.0", "SearchQueryService/3.0.0-rc", "SearchQueryService"), Slash(registrations), Slash(packageBase));
        _indexes[key] = (endpoints, time.GetUtcNow());
        return endpoints;
    }

    /// <summary>Olvida el índice guardado de una galería (al cambiar su dirección o sus credenciales).</summary>
    public void Forget(string url)
    {
        foreach (var key in _indexes.Keys.Where(k => k.StartsWith(url + "\u001f", StringComparison.OrdinalIgnoreCase)).ToList())
            _indexes.TryRemove(key, out _);
    }

    /// <summary>Busca en la galería; una página de <paramref name="take"/> resultados desde <paramref name="skip"/>.</summary>
    public async Task<IReadOnlyList<FeedSearchResult>> SearchAsync(FeedConnection feed, string? query, bool prerelease, int skip, int take, CancellationToken cancellationToken = default)
    {
        var endpoints = await EndpointsAsync(feed, cancellationToken);
        if (endpoints.Search is null)
            throw new PackageFeedException(PackageFeedErrors.NotNuGetV3, T("{0} does not offer the NuGet search service.", feed.Url));
        var url = $"{endpoints.Search}?q={Uri.EscapeDataString(query ?? string.Empty)}&skip={skip}&take={take}&prerelease={(prerelease ? "true" : "false")}&semVerLevel=2.0.0";
        using var document = await GetJsonAsync(feed, url, cancellationToken)
            ?? throw new PackageFeedException(PackageFeedErrors.Unreachable, T("The search of {0} did not answer.", feed.Url));
        var result = new List<FeedSearchResult>();
        if (document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            foreach (var item in data.EnumerateArray())
            {
                if (String(item, "id") is not { } id) continue;
                result.Add(new FeedSearchResult(id, String(item, "version") ?? string.Empty, String(item, "title"), String(item, "description"), Text(item, "authors"),
                    item.TryGetProperty("totalDownloads", out var downloads) && downloads.TryGetInt64(out var count) ? count : null,
                    String(item, "projectUrl"), Text(item, "tags")));
            }
        return result;
    }

    /// <summary>
    /// Todas las versiones publicadas del paquete con sus dependencias, de la más nueva a la más antigua; vacío si la galería
    /// no lo tiene. Las páginas del registro que no vienen dentro del índice se piden aparte.
    /// </summary>
    public async Task<IReadOnlyList<FeedPackageVersion>> VersionsAsync(FeedConnection feed, string packageId, CancellationToken cancellationToken = default)
    {
        var endpoints = await EndpointsAsync(feed, cancellationToken);
        using var index = await GetJsonAsync(feed, $"{endpoints.Registrations}{packageId.ToLowerInvariant()}/index.json", cancellationToken, notFoundIsNull: true);
        if (index is null)
            return [];
        var versions = new List<FeedPackageVersion>();
        if (index.RootElement.TryGetProperty("items", out var pages) && pages.ValueKind == JsonValueKind.Array)
            foreach (var page in pages.EnumerateArray())
            {
                if (page.TryGetProperty("items", out var leaves) && leaves.ValueKind == JsonValueKind.Array)
                    AddLeaves(leaves, versions);
                else if (String(page, "@id") is { } pageUrl)
                {
                    using var pageDocument = await GetJsonAsync(feed, pageUrl, cancellationToken, notFoundIsNull: true);
                    if (pageDocument is not null && pageDocument.RootElement.TryGetProperty("items", out var pageLeaves) && pageLeaves.ValueKind == JsonValueKind.Array)
                        AddLeaves(pageLeaves, versions);
                }
            }
        return [.. versions.DistinctBy(v => v.Version).OrderByDescending(v => v.Version)];
    }

    /// <summary>Descarga el <c>.nupkg</c> de esa versión; lanza <see cref="PackageFeedErrors.PackageNotFound"/> si no está.</summary>
    public async Task<byte[]> DownloadAsync(FeedConnection feed, string packageId, NuGetVersion version, long maxSize, CancellationToken cancellationToken = default)
    {
        var endpoints = await EndpointsAsync(feed, cancellationToken);
        var id = packageId.ToLowerInvariant();
        var normalized = version.ToNormalizedString().ToLowerInvariant();
        using var response = await SendAsync(feed, $"{endpoints.PackageBase}{id}/{normalized}/{id}.{normalized}.nupkg", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new PackageFeedException(PackageFeedErrors.PackageNotFound, T("{0} {1} is not in {2}.", packageId, normalized, feed.Url));
        Ensure(feed, response);
        if (response.Content.Headers.ContentLength > maxSize)
            throw new PackageFormatException(T("The package exceeds {0} MB.", maxSize / 1024 / 1024));
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > maxSize)
                throw new PackageFormatException(T("The package exceeds {0} MB.", maxSize / 1024 / 1024));
        }
        return buffer.ToArray();
    }

    private static void AddLeaves(JsonElement leaves, List<FeedPackageVersion> versions)
    {
        foreach (var leaf in leaves.EnumerateArray())
        {
            if (!leaf.TryGetProperty("catalogEntry", out var entry) || entry.ValueKind != JsonValueKind.Object) continue;
            if (String(entry, "id") is not { } id || !NuGetVersion.TryParse(String(entry, "version"), out var version)) continue;
            var groups = new List<FeedDependencyGroup>();
            if (entry.TryGetProperty("dependencyGroups", out var dependencyGroups) && dependencyGroups.ValueKind == JsonValueKind.Array)
                foreach (var group in dependencyGroups.EnumerateArray())
                {
                    var dependencies = new List<FeedDependency>();
                    if (group.TryGetProperty("dependencies", out var list) && list.ValueKind == JsonValueKind.Array)
                        foreach (var dependency in list.EnumerateArray())
                            if (String(dependency, "id") is { } dependencyId)
                                dependencies.Add(new FeedDependency(dependencyId, String(dependency, "range")));
                    groups.Add(new FeedDependencyGroup(String(group, "targetFramework"), dependencies));
                }
            // nuget.org marca como no listada una versión con la fecha de publicación de 1900.
            var published = DateTimeOffset.TryParse(String(entry, "published"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : (DateTimeOffset?)null;
            var listed = entry.TryGetProperty("listed", out var listedValue) ? listedValue.ValueKind != JsonValueKind.False : published is not { Year: 1900 };
            versions.Add(new FeedPackageVersion(id, version, listed, published is { Year: 1900 } ? null : published, String(entry, "description"), Text(entry, "authors"), groups));
        }
    }

    private async Task<JsonDocument?> GetJsonAsync(FeedConnection feed, string url, CancellationToken cancellationToken, bool notFoundIsNull = false)
    {
        using var response = await SendAsync(feed, url, cancellationToken);
        if (notFoundIsNull && response.StatusCode == HttpStatusCode.NotFound)
            return null;
        Ensure(feed, response);
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        }
        catch (JsonException)
        {
            throw new PackageFeedException(PackageFeedErrors.NotNuGetV3, T("{0} did not answer with JSON: it is not a NuGet v3 feed.", url));
        }
    }

    private async Task<HttpResponseMessage> SendAsync(FeedConnection feed, string url, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme is not ("https" or "http"))
            throw new PackageFeedException(PackageFeedErrors.NotNuGetV3, T("'{0}' is not an http(s) address.", url));
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        if (feed.HasCredentials && SameServer(feed.Url, address))
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"{(string.IsNullOrEmpty(feed.UserName) ? "dotfoundry" : feed.UserName)}:{feed.Password}")));
        try
        {
            return await http.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new PackageFeedException(PackageFeedErrors.Unreachable, T("{0} cannot be reached: {1}", address.GetLeftPart(UriPartial.Authority), ex.Message));
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PackageFeedException(PackageFeedErrors.Unreachable, T("{0} did not answer in time.", address.GetLeftPart(UriPartial.Authority)));
        }
    }

    /// <summary>Las credenciales solo viajan al servidor del índice (mismo esquema, host y puerto).</summary>
    public static bool SameServer(string feedUrl, Uri address)
        => Uri.TryCreate(feedUrl, UriKind.Absolute, out var feed)
           && string.Equals(feed.Scheme, address.Scheme, StringComparison.OrdinalIgnoreCase)
           && string.Equals(feed.Host, address.Host, StringComparison.OrdinalIgnoreCase)
           && feed.Port == address.Port;

    private static void Ensure(FeedConnection feed, HttpResponseMessage response)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new PackageFeedException(PackageFeedErrors.Unauthorized, feed.HasCredentials
                ? T("{0} rejected the credentials of the feed ({1}). Check the user name and the token, and that the token can read packages.", feed.Url, (int)response.StatusCode)
                : T("{0} asks for credentials ({1}). Give the feed a user name and a password or token.", feed.Url, (int)response.StatusCode));
        if (!response.IsSuccessStatusCode)
            throw new PackageFeedException(PackageFeedErrors.Unreachable, T("{0} answered {1} {2}.", response.RequestMessage?.RequestUri?.GetLeftPart(UriPartial.Path) ?? feed.Url,
                (int)response.StatusCode, response.ReasonPhrase ?? string.Empty));
    }

    private static string Slash(string url) => url.EndsWith('/') ? url : url + "/";

    private static string? String(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Un texto que unas galerías dan como cadena y otras como lista (autores, etiquetas).</summary>
    private static string? Text(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Array => string.Join(", ", value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString())),
            _ => null,
        };
    }
}
