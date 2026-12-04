using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using NuGet.Versioning;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Extensions.Gallery;

/// <summary>How to reach a gallery: the v3 service index and, if private, user name and password (or token) in plain text.</summary>
public sealed record FeedConnection(string Url, string? UserName = null, string? Password = null)
{
    public bool HasCredentials => !string.IsNullOrEmpty(Password);
}

/// <summary>A package found when searching a gallery (what <c>SearchQueryService</c> returns).</summary>
public sealed record FeedSearchResult(string Id, string Version, string? Title, string? Description, string? Authors, long? TotalDownloads, string? ProjectUrl, string? Tags);

/// <summary>A dependency in one of the package's dependency groups, with its range as NuGet publishes it (<c>[1.0.0, )</c>).</summary>
public sealed record FeedDependency(string Id, string? Range);

/// <summary>A package's dependencies for a framework (<c>net10.0</c>); without a framework, for all.</summary>
public sealed record FeedDependencyGroup(string? TargetFramework, IReadOnlyList<FeedDependency> Dependencies);

/// <summary>A published package version with its dependencies (from <c>RegistrationsBaseUrl</c>).</summary>
public sealed record FeedPackageVersion(string Id, NuGetVersion Version, bool Listed, DateTimeOffset? Published, string? Description, string? Authors,
    IReadOnlyList<FeedDependencyGroup> DependencyGroups);

/// <summary>A gallery that does not respond, requires credentials we lack, or is not a NuGet v3 feed. The message carries the DF code.</summary>
public sealed class PackageFeedException(string code, string message) : Exception($"{message} ({code})")
{
    public string Code { get; } = code;
}

/// <summary>
/// Minimal NuGet v3 protocol client: service index, search, registration (versions with dependencies) and
/// <c>.nupkg</c> download. It uses <see cref="HttpClient"/> directly to control each request's credentials: they are sent
/// as basic authentication only to addresses on the same server as the index (an Azure DevOps token never leaves for
/// another domain, and .NET strips it on redirect). Works with nuget.org, Azure DevOps Artifacts, GitHub Packages and any
/// v3 server. Singleton: caches each gallery's index for a few minutes.
/// </summary>
public sealed class NuGetFeedClient(IHttpClientFactory http, TimeProvider time)
{
    /// <summary>The name of the named HTTP client (gzip decompression, timeout).</summary>
    public const string HttpClientName = "DotFoundry.PackageFeeds";

    /// <summary>How long a gallery's service index is cached.</summary>
    public static readonly TimeSpan IndexLifetime = TimeSpan.FromMinutes(30);

    private readonly ConcurrentDictionary<string, (FeedEndpoints Endpoints, DateTimeOffset At)> _indexes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The addresses of the services the platform uses.</summary>
    public sealed record FeedEndpoints(string? Search, string Registrations, string PackageBase);

    /// <summary>Reads the service index (or takes it from the cache). Also verifies the gallery is reachable and the credentials work.</summary>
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

    /// <summary>Drops a gallery's cached index (when its address or credentials change).</summary>
    public void Forget(string url)
    {
        foreach (var key in _indexes.Keys.Where(k => k.StartsWith(url + "\u001f", StringComparison.OrdinalIgnoreCase)).ToList())
            _indexes.TryRemove(key, out _);
    }

    /// <summary>Searches the gallery; one page of <paramref name="take"/> results starting at <paramref name="skip"/>.</summary>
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
    /// All published versions of the package with their dependencies, newest first; empty if the gallery does not have it.
    /// Registration pages not inlined in the index are requested separately.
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

    /// <summary>Downloads the <c>.nupkg</c> of that version; throws <see cref="PackageFeedErrors.PackageNotFound"/> if it is missing.</summary>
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
            // nuget.org marks an unlisted version with a 1900 publish date.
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

    /// <summary>Credentials only travel to the index's server (same scheme, host and port).</summary>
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

    /// <summary>A text some galleries return as a string and others as an array (authors, tags).</summary>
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
