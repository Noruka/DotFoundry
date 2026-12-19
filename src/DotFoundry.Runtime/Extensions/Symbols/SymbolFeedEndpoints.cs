using DotFoundry.Runtime.Api;
using DotFoundry.Runtime.Security;
using DotFoundry.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DotFoundry.Runtime.Extensions.Symbols;

/// <summary>
/// An environment's symbol feed: a read-only NuGet v3 feed at <c>/{tenant}/{environment}/_feed/v3/index.json</c> with
/// the extension packages installed there (as installed, PDBs included, or only their structure when the extension
/// hides its code) and the platform packages at the instance's
/// version. Only the flat container (<c>PackageBaseAddress</c>) is offered: it is all <c>dotnet restore</c> needs.
/// <c>manifest.json</c> lists the same packages for <c>dotnet dotfoundry symbols</c>. The host requires an M2M client
/// (HTTP Basic with its client id and secret, or its token) on the returned group; the client must also be allowed to
/// open the Symbol packages page in that environment (<c>DF0431</c>).
/// </summary>
public static class SymbolFeedEndpoints
{
    public const string Segment = "_feed";
    public const string Pattern = "/{tenant}/{environment}/" + Segment;

    /// <summary>The address of an environment's service index, relative to the instance.</summary>
    public static string IndexPath(string tenant, string environment) => $"/{tenant}/{environment}/{Segment}/v3/index.json";

    public static RouteGroupBuilder MapDotFoundrySymbolFeed(this IEndpointRouteBuilder endpoints)
    {
        var feed = endpoints.MapGroup(Pattern);
        feed.RequireRateLimiting(ApiEndpoints.RatePolicy);
        feed.MapGet("/v3/index.json", (HttpContext http, string tenant, string environment) => RunAsync(http, tenant, environment, _ =>
        {
            var flat = $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}/{tenant}/{environment}/{Segment}/v3/flat/";
            return Task.FromResult(Results.Json(new { version = "3.0.0", resources = new object[] { new Dictionary<string, string> { ["@id"] = flat, ["@type"] = "PackageBaseAddress/3.0.0" } } }));
        }));
        feed.MapGet("/v3/flat/{id}/index.json", (HttpContext http, string tenant, string environment, string id) => RunAsync(http, tenant, environment, async symbols =>
        {
            var versions = await symbols.VersionsAsync(id, http.RequestAborted);
            return versions.Count == 0 ? Results.NotFound() : Results.Json(new { versions = versions.Select(SymbolFeed.Normalize).Distinct().ToArray() });
        }));
        feed.MapGet("/v3/flat/{id}/{version}/{file}", (HttpContext http, string tenant, string environment, string id, string version, string file) => RunAsync(http, tenant, environment, async symbols =>
        {
            var normalized = SymbolFeed.Normalize(version);
            var lowerId = id.ToLowerInvariant();
            if (!string.Equals(file, $"{lowerId}.{normalized}.nupkg", StringComparison.OrdinalIgnoreCase))
                return Results.NotFound();
            if (symbols.PlatformPackageAddress(id, version) is { } platform)
                return Results.Redirect(platform.ToString());
            return await symbols.ContentAsync(id, version, http.RequestAborted) is { } content
                ? Results.File(content, "application/octet-stream", file)
                : Results.NotFound();
        }));
        feed.MapGet("/manifest.json", (HttpContext http, string tenant, string environment) => RunAsync(http, tenant, environment, async symbols => Results.Json(new
        {
            environment = $"{tenant}/{environment}",
            platformVersion = SymbolFeed.PlatformVersion,
            feed = $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}{IndexPath(tenant, environment)}",
            packages = (await symbols.ListAsync(http.RequestAborted)).Select(p => new { id = p.Id, version = p.Version, kind = p.Kind.ToString(), name = p.Name, hasSymbols = p.HasSymbols, showsCode = p.ShowsCode }),
        })));
        // Anything else under the feed is a real 404, not the pages' catch-all route.
        feed.Map("/{**rest}", () => Results.NotFound());
        return feed;
    }

    private static async Task<IResult> RunAsync(HttpContext http, string tenant, string environment, Func<SymbolFeed, Task<IResult>> handle)
    {
        if (http.RequestServices.GetService<SymbolFeedOptions>() is { Enabled: false })
            return Results.NotFound();
        try
        {
            http.RequestServices.GetRequiredService<ApiService>().UseEnvironment(http, tenant, environment);
        }
        catch (ApiService.ApiStatusException ex)
        {
            return Results.Json(new { error = new { code = ex.Code, message = ex.Message } }, statusCode: ex.Status);
        }
        catch (PermissionDeniedException ex)
        {
            return Results.Json(new { error = new { code = "Forbidden", message = ex.Message } }, statusCode: StatusCodes.Status403Forbidden);
        }
        if (!(http.RequestServices.GetService<IPermissions>() ?? AllowAllPermissions.Instance).CanRun(typeof(Platform.SymbolPackageList)))
            return Results.Json(new { error = new { code = SymbolFeedErrors.FeedNotAllowed, message = $"This API client may not use the symbol feed of '{tenant}/{environment}': give it a role that can open the Symbol packages page. ({SymbolFeedErrors.FeedNotAllowed})" } },
                statusCode: StatusCodes.Status403Forbidden);
        return await handle(http.RequestServices.GetRequiredService<SymbolFeed>());
    }
}
