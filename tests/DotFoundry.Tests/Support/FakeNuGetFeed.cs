using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace DotFoundry.Tests.Support;

/// <summary>
/// Una galería NuGet v3 de mentira, en memoria: índice de servicios, búsqueda (con <c>tags:</c>), registro (en una página
/// dentro del índice o en páginas aparte) y descarga, con autenticación básica opcional. Es también la
/// <see cref="IHttpClientFactory"/> de la prueba y anota cada petición con su cabecera de autorización.
/// </summary>
public sealed class FakeNuGetFeed(string baseUrl = "https://feed.test/nuget") : HttpMessageHandler, IHttpClientFactory
{
    public sealed record Package(string Id, string Version, string? SdkRange, byte[] Content, string? Tags = null, bool Listed = true, string Framework = "net10.0");

    public string Url => $"{baseUrl}/v3/index.json";
    public List<Package> Packages { get; } = [];
    public string? Password { get; set; }
    /// <summary>Si las páginas del registro van fuera del índice (como en un paquete con muchas versiones en nuget.org).</summary>
    public bool PagedRegistrations { get; set; }
    /// <summary>La descarga vive en otro servidor (como el almacenamiento al que redirige Azure DevOps).</summary>
    public string? DownloadHost { get; set; }
    public List<(string Url, string? Authorization)> Requests { get; } = [];

    public FakeNuGetFeed Add(string id, string version, string? sdkRange = "[0.1.0, )", byte[]? content = null, string? tags = null, bool listed = true, string framework = "net10.0")
    {
        Packages.Add(new Package(id, version, sdkRange, content ?? TestPackages.Build(id, version), tags, listed, framework));
        return this;
    }

    public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.ToString();
        lock (Requests) Requests.Add((url, request.Headers.Authorization?.ToString()));
        return Task.FromResult(Respond(request, request.RequestUri!));
    }

    private HttpResponseMessage Respond(HttpRequestMessage request, Uri uri)
    {
        var url = uri.GetLeftPart(UriPartial.Path);
        var download = DownloadHost ?? baseUrl;
        if (url.StartsWith(download + "/flat/", StringComparison.OrdinalIgnoreCase) && DownloadHost is not null)
            return Download(url[(download.Length + 6)..]);
        if (!url.StartsWith(baseUrl, StringComparison.OrdinalIgnoreCase))
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        if (Password is not null)
        {
            var expected = Convert.ToBase64String(Encoding.UTF8.GetBytes("pat:" + Password));
            if (request.Headers.Authorization is not { Scheme: "Basic" } header || header.Parameter != expected)
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }
        var path = url[baseUrl.Length..];
        if (path == "/v3/index.json")
            return Json(new
            {
                version = "3.0.0",
                resources = new object[]
                {
                    new Dictionary<string, object> { ["@id"] = $"{baseUrl}/query", ["@type"] = "SearchQueryService" },
                    new Dictionary<string, object> { ["@id"] = $"{baseUrl}/registration/", ["@type"] = "RegistrationsBaseUrl/3.6.0" },
                    new Dictionary<string, object> { ["@id"] = $"{download}/flat/", ["@type"] = "PackageBaseAddress/3.0.0" },
                },
            });
        if (path == "/query")
        {
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
            var q = query["q"] ?? "";
            var ids = Packages.Where(p => p.Listed).GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
                .Where(g => q.Length == 0 || (q.StartsWith("tags:") ? g.Any(p => (p.Tags ?? "").Split(' ').Contains(q[5..])) : g.Key.Contains(q, StringComparison.OrdinalIgnoreCase)))
                .Skip(int.Parse(query["skip"] ?? "0")).Take(int.Parse(query["take"] ?? "20")).ToList();
            return Json(new
            {
                totalHits = ids.Count,
                data = ids.Select(g => new { id = g.Key, version = g.Last().Version, title = g.Key + " title", description = "About " + g.Key, authors = new[] { "Tests" }, totalDownloads = 42, tags = (g.Last().Tags ?? "").Split(' ') }),
            });
        }
        if (path.StartsWith("/registration/"))
        {
            var parts = path["/registration/".Length..].Split('/');
            var versions = Packages.Where(p => string.Equals(p.Id, parts[0], StringComparison.OrdinalIgnoreCase)).ToList();
            if (versions.Count == 0) return new HttpResponseMessage(HttpStatusCode.NotFound);
            object Leaf(Package p) => new
            {
                catalogEntry = new Dictionary<string, object?>
                {
                    ["id"] = p.Id, ["version"] = p.Version, ["listed"] = p.Listed, ["published"] = "2026-11-01T10:00:00+00:00", ["description"] = "About " + p.Id, ["authors"] = "Tests",
                    ["dependencyGroups"] = new[]
                    {
                        new Dictionary<string, object?>
                        {
                            ["targetFramework"] = p.Framework,
                            ["dependencies"] = p.SdkRange is null ? [new { id = "Newtonsoft.Json", range = "[13.0.1, )" }] : new[] { new { id = "DotFoundry.Sdk", range = p.SdkRange } },
                        },
                    },
                },
            };
            if (parts[1] == "index.json")
                return Json(new
                {
                    items = PagedRegistrations
                        ? versions.Select(v => (object)new Dictionary<string, object> { ["@id"] = $"{baseUrl}/registration/{parts[0]}/page/{v.Version}.json", ["count"] = 1 }).ToArray()
                        : [new { items = versions.Select(Leaf).ToArray() }],
                });
            var version = parts[2][..^5];
            return Json(new { items = versions.Where(v => v.Version == version).Select(Leaf).ToArray() });
        }
        if (path.StartsWith("/flat/"))
            return Download(path[6..]);
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private HttpResponseMessage Download(string path)
    {
        var parts = path.Split('/');
        var package = Packages.FirstOrDefault(p => string.Equals(p.Id, parts[0], StringComparison.OrdinalIgnoreCase) && string.Equals(p.Version, parts[1], StringComparison.OrdinalIgnoreCase));
        if (package is null) return new HttpResponseMessage(HttpStatusCode.NotFound);
        var content = new ByteArrayContent(package.Content);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static HttpResponseMessage Json(object value)
        => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}
