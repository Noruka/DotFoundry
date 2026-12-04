using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NuGet.Frameworks;
using NuGet.Versioning;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Extensions.Gallery;

/// <summary>
/// The DotFoundry.Sdk version this platform offers: a gallery extension can be installed if the range of its
/// DotFoundry.Sdk dependency accepts it. Defaults to the version of the loaded SDK assembly.
/// </summary>
public sealed record PlatformSdkVersion(NuGetVersion Version)
{
    /// <summary>The SDK package id: what makes a NuGet package an extension.</summary>
    public const string PackageId = "DotFoundry.Sdk";

    public static PlatformSdkVersion Current { get; } = new(Read(typeof(TableEntity).Assembly));

    private static NuGetVersion Read(Assembly sdk)
    {
        var informational = sdk.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (NuGetVersion.TryParse(informational, out var version))
            return new NuGetVersion(version.Version, version.ReleaseLabels, null, null);
        return new NuGetVersion(sdk.GetName().Version ?? new Version(0, 0, 0));
    }
}

/// <summary>An interpreted gallery package version: whether it is an extension and which SDK it requires.</summary>
public sealed record GalleryVersionInfo(NuGetVersion Version, DateTimeOffset? Published, bool IsExtension, VersionRange? SdkRange, bool FrameworkFits)
{
    /// <summary>Whether this platform can install it: it depends on DotFoundry.Sdk with a range that accepts the platform version.</summary>
    public bool CompatibleWith(PlatformSdkVersion sdk) => IsExtension && FrameworkFits && (SdkRange is null || SdkRange.Satisfies(sdk.Version));

    /// <summary>The SDK range as a project would write it (<c>&gt;= 0.1.0</c>).</summary>
    public string? SdkText => SdkRange?.PrettyPrint() is { Length: > 0 } pretty ? pretty.Trim('(', ')') : SdkRange?.ToNormalizedString();
}

/// <summary>An extension package from a gallery, with its versions from newest to oldest.</summary>
public sealed record GalleryPackageInfo(string Feed, string Id, string? Title, string? Description, string? Authors, long? Downloads, string? ProjectUrl,
    IReadOnlyList<GalleryVersionInfo> Versions)
{
    /// <summary>The version that would be installed: the newest compatible one, stable unless the gallery allows prereleases (or there is no other).</summary>
    public GalleryVersionInfo? Best(PlatformSdkVersion sdk, bool prerelease)
    {
        var compatible = Versions.Where(v => v.CompatibleWith(sdk)).ToList();
        return compatible.FirstOrDefault(v => prerelease || !v.Version.IsPrerelease);
    }
}

/// <summary>What was read from a gallery: its extensions or the error it failed with.</summary>
public sealed record GalleryFeedContent(string Feed, IReadOnlyList<GalleryPackageInfo> Packages, string? Error, DateTimeOffset ReadAt);

/// <summary>
/// Cache of what was read from the galleries (singleton): reading a gallery takes one search plus one request per package,
/// so it is kept for <see cref="PackageFeedOptions.CacheLifetime"/>. Environment-independent: installed state is merged
/// at render time.
/// </summary>
public sealed class GalleryCache
{
    private readonly ConcurrentDictionary<string, GalleryFeedContent> _feeds = new(StringComparer.OrdinalIgnoreCase);

    public GalleryFeedContent? Find(string feed, DateTimeOffset now, TimeSpan lifetime)
        => _feeds.TryGetValue(feed, out var content) && now - content.ReadAt < lifetime ? content : null;

    public void Set(GalleryFeedContent content) => _feeds[content.Feed] = content;

    public void Clear(string feed) => _feeds.TryRemove(feed, out _);

    public void Clear() => _feeds.Clear();
}

/// <summary>An update found for an installed extension.</summary>
public sealed record ExtensionUpdate(string ExtensionId, string InstalledVersion, string AvailableVersion, string Feed);

/// <summary>
/// An environment's extension gallery: lists the extensions in the galleries the environment can see (NuGet packages that
/// depend on DotFoundry.Sdk), their versions and whether this platform supports them; installs a version (downloads it
/// and puts it through the same cycle as a manually uploaded package: background validation and, if valid, install)
/// and checks for updates of what is installed.
/// </summary>
public sealed class ExtensionGalleryService(PackageFeedService feeds, NuGetFeedClient client, GalleryCache cache, ExtensionPackageService packages,
    IDbContextFactory<PlatformDbContext> factory, EnvironmentAccessor session, PackageFeedOptions options, PlatformSdkVersion sdk, TimeProvider time,
    ILogger<ExtensionGalleryService> logger)
{
    private static readonly NuGetFramework Target = NuGetFramework.Parse(ExtensionPackageReader.TargetFramework);

    public PlatformSdkVersion Sdk => sdk;

    /// <summary>The active galleries visible to the session's environment.</summary>
    public Task<IReadOnlyList<PackageFeed>> FeedsAsync(CancellationToken cancellationToken = default) => feeds.ForEnvironmentAsync(session.Current, cancellationToken);

    /// <summary>
    /// What each of the environment's galleries offers. A failing gallery does not hide the others: its content carries the
    /// error. With <paramref name="refresh"/> everything is read again.
    /// </summary>
    public async Task<IReadOnlyList<GalleryFeedContent>> BrowseAsync(bool refresh = false, CancellationToken cancellationToken = default)
    {
        var result = new List<GalleryFeedContent>();
        foreach (var feed in await FeedsAsync(cancellationToken))
            result.Add(await ReadFeedAsync(feed, refresh, cancellationToken));
        return result;
    }

    /// <summary>A gallery's extensions (from the cache, if recent).</summary>
    public async Task<GalleryFeedContent> ReadFeedAsync(PackageFeed feed, bool refresh, CancellationToken cancellationToken)
    {
        if (!refresh && cache.Find(feed.Name, time.GetUtcNow(), options.CacheLifetime) is { } cached)
            return cached;
        GalleryFeedContent content;
        try
        {
            var connection = feeds.Connection(feed);
            var found = new List<FeedSearchResult>();
            const int page = 100;
            while (found.Count < options.MaxSearchResults)
            {
                var batch = await client.SearchAsync(connection, feed.SearchQuery, prerelease: true, found.Count, Math.Min(page, options.MaxSearchResults - found.Count), cancellationToken);
                found.AddRange(batch);
                if (batch.Count < page) break;
            }
            var infos = new ConcurrentBag<GalleryPackageInfo>();
            await Parallel.ForEachAsync(found.DistinctBy(f => f.Id, StringComparer.OrdinalIgnoreCase), new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = cancellationToken },
                async (item, token) =>
                {
                    var versions = Interpret(await client.VersionsAsync(connection, item.Id, token));
                    // Only packages that depend on DotFoundry.Sdk are extensions.
                    if (versions.Any(v => v.IsExtension))
                        infos.Add(new GalleryPackageInfo(feed.Name, item.Id, item.Title, item.Description, item.Authors, item.TotalDownloads, item.ProjectUrl, versions));
                });
            content = new GalleryFeedContent(feed.Name, [.. infos.OrderBy(i => i.Id, StringComparer.OrdinalIgnoreCase)], null, time.GetUtcNow());
        }
        catch (PackageFeedException ex)
        {
            logger.LogWarning("Package feed {Feed} could not be read: {Error}", feed.Name, ex.Message);
            content = new GalleryFeedContent(feed.Name, [], ex.Message, time.GetUtcNow());
        }
        cache.Set(content);
        return content;
    }

    /// <summary>
    /// A gallery package with all its versions, whether or not the search returns it (e.g. a package without the tag on
    /// nuget.org): it is read directly by id. Null if the gallery does not have it.
    /// </summary>
    public async Task<GalleryPackageInfo?> FindAsync(string feedName, string packageId, CancellationToken cancellationToken = default)
    {
        var feed = await feeds.RequireAsync(session.Current, feedName, cancellationToken);
        if (cache.Find(feed.Name, time.GetUtcNow(), options.CacheLifetime)?.Packages.FirstOrDefault(p => string.Equals(p.Id, packageId, StringComparison.OrdinalIgnoreCase)) is { } known)
            return known;
        var versions = await client.VersionsAsync(feeds.Connection(feed), packageId, cancellationToken);
        return versions.Count == 0 ? null : new GalleryPackageInfo(feed.Name, versions[0].Id, null, versions[0].Description, versions[0].Authors, null, null, Interpret(versions));
    }

    /// <summary>
    /// Downloads the version (or the newest compatible one) and stores it as an uploaded package sourced from the gallery: it
    /// is validated in the background and, if valid, installs itself. Rejects anything that is not an extension or requires
    /// another SDK (DF0374).
    /// </summary>
    public async Task<ExtensionPackage> InstallAsync(string feedName, string packageId, string? version = null, CancellationToken cancellationToken = default)
    {
        // Before downloading anything: only the super administrator brings new code into the environment.
        await packages.RequireAdministratorAsync(cancellationToken);
        var feed = await feeds.RequireAsync(session.Current, feedName, cancellationToken);
        var package = await FindAsync(feedName, packageId, cancellationToken)
            ?? throw new PackageFeedException(PackageFeedErrors.PackageNotFound, T("{0} is not in the package feed '{1}'.", packageId, feed.Name));
        GalleryVersionInfo chosen;
        if (string.IsNullOrWhiteSpace(version))
            chosen = package.Best(sdk, feed.IncludePrerelease) ?? package.Best(sdk, prerelease: true)
                ?? throw new PackageFeedException(PackageFeedErrors.IncompatibleSdk, Incompatible(package, package.Versions.FirstOrDefault()));
        else
        {
            if (!NuGetVersion.TryParse(version, out var wanted) || package.Versions.FirstOrDefault(v => v.Version == wanted) is not { } match)
                throw new PackageFeedException(PackageFeedErrors.PackageNotFound, T("{0} {1} is not in the package feed '{2}'.", package.Id, version, feed.Name));
            if (!match.CompatibleWith(sdk))
                throw new PackageFeedException(PackageFeedErrors.IncompatibleSdk, Incompatible(package, match));
            chosen = match;
        }

        var versionText = chosen.Version.ToNormalizedString();
        await using (var context = await factory.CreateDbContextAsync(cancellationToken))
        {
            var same = await context.Set<ExtensionPackage>().Where(p => p.ExtensionId.ToLower() == package.Id.ToLower() && p.Version == versionText)
                .Select(p => new { p.SystemId, p.Status }).ToListAsync(cancellationToken);
            if (same.Any(p => p.Status == PackageStatus.Installed))
                throw new InvalidOperationException(T("{0} {1} is already installed.", package.Id, versionText));
            if (same.Any(p => p.Status is PackageStatus.Uploaded or PackageStatus.Validating))
                throw new InvalidOperationException(T("{0} {1} is already being validated.", package.Id, versionText));
            // A previous attempt at the same version (invalid, failed or uninstalled) is replaced by the new download.
            foreach (var old in same)
                await packages.DeleteAsync(old.SystemId, cancellationToken);
        }

        var bytes = await client.DownloadAsync(feeds.Connection(feed), package.Id, chosen.Version, ExtensionPackageService.MaxPackageSize, cancellationToken);
        using var content = new MemoryStream(bytes, writable: false);
        return await packages.UploadAsync($"{package.Id.ToLowerInvariant()}.{versionText}.nupkg", content, cancellationToken, source: feed.Name, autoInstall: true);
    }

    /// <summary>
    /// Searches the environment's galleries for a newer compatible version of each extension installed as a package (in the
    /// gallery it came from or, if uploaded manually, in any gallery that has it) and records it on its row. Returns what was found.
    /// </summary>
    public async Task<IReadOnlyList<ExtensionUpdate>> CheckUpdatesAsync(CancellationToken cancellationToken = default)
    {
        var visible = await FeedsAsync(cancellationToken);
        var now = time.GetUtcNow();
        var updates = new List<ExtensionUpdate>();
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        var installed = await context.Set<ExtensionPackage>().AsNoTracking().Where(p => p.Status == PackageStatus.Installed)
            .Select(p => new { p.SystemId, p.ExtensionId, p.Version, p.Source }).ToListAsync(cancellationToken);
        var found = new Dictionary<Guid, (string? Version, string? Feed)>();
        foreach (var package in installed)
        {
            found[package.SystemId] = (null, null);
            if (!NuGetVersion.TryParse(package.Version, out var current)) continue;
            var own = visible.FirstOrDefault(f => string.Equals(f.Name, package.Source, StringComparison.OrdinalIgnoreCase));
            foreach (var feed in own is not null ? [own] : visible)
            {
                try
                {
                    var best = (await FindAsync(feed.Name, package.ExtensionId, cancellationToken))?.Best(sdk, feed.IncludePrerelease || current.IsPrerelease);
                    if (best is null || best.Version <= current) continue;
                    if (found[package.SystemId].Version is { } other && NuGetVersion.Parse(other) >= best.Version) continue;
                    found[package.SystemId] = (best.Version.ToNormalizedString(), feed.Name);
                }
                catch (PackageFeedException ex)
                {
                    logger.LogWarning("Updates of {Extension} could not be checked in {Feed}: {Error}", package.ExtensionId, feed.Name, ex.Message);
                }
            }
            if (found[package.SystemId] is { Version: { } available, Feed: { } from })
                updates.Add(new ExtensionUpdate(package.ExtensionId, package.Version, available, from));
        }
        await UnitOfWorkScope.RunAsync(factory, async db =>
        {
            foreach (var row in await db.Set<ExtensionPackage>().Where(p => p.Status == PackageStatus.Installed).ToListAsync(cancellationToken))
            {
                if (!found.TryGetValue(row.SystemId, out var update)) continue;
                row.AvailableVersion = update.Version;
                row.AvailableFrom = update.Feed;
                row.UpdateCheckedAt = now;
            }
        }, cancellationToken);
        return updates;
    }

    /// <summary>Installs the update recorded on an installed package.</summary>
    public async Task<ExtensionPackage> UpdateAsync(Guid packageId, CancellationToken cancellationToken = default)
    {
        // Before downloading anything: only the super administrator brings new code into the environment.
        await packages.RequireAdministratorAsync(cancellationToken);
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        var row = await context.Set<ExtensionPackage>().AsNoTracking().Where(p => p.SystemId == packageId)
            .Select(p => new { p.ExtensionId, p.AvailableVersion, p.AvailableFrom }).FirstAsync(cancellationToken);
        if (row.AvailableVersion is null || row.AvailableFrom is null)
            throw new InvalidOperationException(T("There is no update available for {0}. Check for updates first.", row.ExtensionId));
        return await InstallAsync(row.AvailableFrom, row.ExtensionId, row.AvailableVersion, cancellationToken);
    }

    /// <summary>The versions installed in the environment by extension id (lower case).</summary>
    public async Task<IReadOnlyDictionary<string, string>> InstalledVersionsAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        return (await context.Set<ExtensionPackage>().AsNoTracking().Where(p => p.Status == PackageStatus.Installed)
                .Select(p => new { p.ExtensionId, p.Version }).ToListAsync(cancellationToken))
            .GroupBy(p => p.ExtensionId, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Version, StringComparer.OrdinalIgnoreCase);
    }

    private string Incompatible(GalleryPackageInfo package, GalleryVersionInfo? version)
    {
        if (version is null || !version.IsExtension)
            return T("{0} is not a DotFoundry extension: it does not depend on {1}.", package.Id, PlatformSdkVersion.PackageId);
        if (!version.FrameworkFits)
            return T("{0} {1} is not built for {2}.", package.Id, version.Version.ToNormalizedString(), ExtensionPackageReader.TargetFramework);
        return T("{0} {1} needs {2} {3} and this platform has {4}.", package.Id, version.Version.ToNormalizedString(), PlatformSdkVersion.PackageId, version.SdkText ?? "", sdk.Version.ToNormalizedString());
    }

    /// <summary>Interprets the published versions: the dependency group closest to net10.0 and, within it, the SDK dependency.</summary>
    public static IReadOnlyList<GalleryVersionInfo> Interpret(IReadOnlyList<FeedPackageVersion> versions)
    {
        var reducer = new FrameworkReducer();
        var result = new List<GalleryVersionInfo>();
        foreach (var version in versions.Where(v => v.Listed))
        {
            var groups = version.DependencyGroups.Select(g => (Group: g, Framework: string.IsNullOrWhiteSpace(g.TargetFramework) ? NuGetFramework.AnyFramework : NuGetFramework.Parse(g.TargetFramework))).ToList();
            var isExtension = groups.Any(g => g.Group.Dependencies.Any(IsSdk));
            var nearest = groups.Count == 0 ? null : reducer.GetNearest(Target, groups.Select(g => g.Framework));
            var chosen = nearest is null ? null : groups.First(g => g.Framework.Equals(nearest)).Group;
            var dependency = chosen?.Dependencies.FirstOrDefault(IsSdk);
            VersionRange? range = null;
            if (dependency?.Range is { Length: > 0 } text && !VersionRange.TryParse(text, out range))
                range = null;
            result.Add(new GalleryVersionInfo(version.Version, version.Published, isExtension, range, FrameworkFits: dependency is not null));
        }
        return result;

        static bool IsSdk(FeedDependency dependency) => string.Equals(dependency.Id, PlatformSdkVersion.PackageId, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>The daily job that checks for updates of the extensions installed in each environment.</summary>
public sealed class GalleryUpdateJob(EnvironmentRegistry registry, Microsoft.Extensions.DependencyInjection.IServiceScopeFactory scopes, ILogger<GalleryUpdateJob> logger)
{
    public const string RecurringJobId = "dotfoundry:extension-updates";

    [Hangfire.AutomaticRetry(Attempts = 0)]
    public async Task CheckAllAsync(CancellationToken cancellationToken)
    {
        foreach (var runtime in registry.Environments.Where(e => !e.IsControlPlane))
        {
            try
            {
                await using var scope = runtime.CreateScope(scopes);
                var updates = await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<ExtensionGalleryService>(scope.ServiceProvider).CheckUpdatesAsync(cancellationToken);
                if (updates.Count > 0)
                    logger.LogInformation("{Count} extension update(s) available in {Environment}.", updates.Count, runtime.Name);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Extension updates of {Environment} could not be checked.", runtime.Name);
            }
        }
    }
}
