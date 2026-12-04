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
/// La versión de DotFoundry.Sdk que ofrece esta plataforma: una extensión de una galería se puede instalar si el rango de su
/// dependencia de DotFoundry.Sdk la admite. Por defecto, la del ensamblado del SDK cargado.
/// </summary>
public sealed record PlatformSdkVersion(NuGetVersion Version)
{
    /// <summary>El id del paquete del SDK: lo que hace de un paquete NuGet una extensión.</summary>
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

/// <summary>Una versión de un paquete de la galería ya interpretada: si es una extensión y qué SDK pide.</summary>
public sealed record GalleryVersionInfo(NuGetVersion Version, DateTimeOffset? Published, bool IsExtension, VersionRange? SdkRange, bool FrameworkFits)
{
    /// <summary>Si esta plataforma la puede instalar: depende de DotFoundry.Sdk en un rango que admite la versión de la plataforma.</summary>
    public bool CompatibleWith(PlatformSdkVersion sdk) => IsExtension && FrameworkFits && (SdkRange is null || SdkRange.Satisfies(sdk.Version));

    /// <summary>El rango del SDK como lo escribiría un proyecto (<c>&gt;= 0.1.0</c>).</summary>
    public string? SdkText => SdkRange?.PrettyPrint() is { Length: > 0 } pretty ? pretty.Trim('(', ')') : SdkRange?.ToNormalizedString();
}

/// <summary>Un paquete de extensión de una galería, con sus versiones de la más nueva a la más antigua.</summary>
public sealed record GalleryPackageInfo(string Feed, string Id, string? Title, string? Description, string? Authors, long? Downloads, string? ProjectUrl,
    IReadOnlyList<GalleryVersionInfo> Versions)
{
    /// <summary>La versión que se instalaría: la compatible más nueva, estable salvo que la galería admita preliminares (o no haya otra).</summary>
    public GalleryVersionInfo? Best(PlatformSdkVersion sdk, bool prerelease)
    {
        var compatible = Versions.Where(v => v.CompatibleWith(sdk)).ToList();
        return compatible.FirstOrDefault(v => prerelease || !v.Version.IsPrerelease);
    }
}

/// <summary>Lo leído de una galería: sus extensiones o el error con el que falló.</summary>
public sealed record GalleryFeedContent(string Feed, IReadOnlyList<GalleryPackageInfo> Packages, string? Error, DateTimeOffset ReadAt);

/// <summary>
/// Memoria de lo leído de las galerías (singleton): leer una galería son una búsqueda y una petición por paquete, así que se
/// guarda <see cref="PackageFeedOptions.CacheLifetime"/>. No depende del entorno: lo instalado se cruza al pintar.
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

/// <summary>Una actualización encontrada para una extensión instalada.</summary>
public sealed record ExtensionUpdate(string ExtensionId, string InstalledVersion, string AvailableVersion, string Feed);

/// <summary>
/// La galería de extensiones de un entorno (03/12/2026): lista las extensiones de las galerías que ve el entorno (paquetes
/// NuGet que dependen de DotFoundry.Sdk), sus versiones y si esta plataforma las admite; instala una versión (la descarga y
/// la deja en el mismo ciclo que un paquete subido a mano: validación en segundo plano y, si vale, instalación) y busca
/// actualizaciones de lo instalado.
/// </summary>
public sealed class ExtensionGalleryService(PackageFeedService feeds, NuGetFeedClient client, GalleryCache cache, ExtensionPackageService packages,
    IDbContextFactory<PlatformDbContext> factory, EnvironmentAccessor session, PackageFeedOptions options, PlatformSdkVersion sdk, TimeProvider time,
    ILogger<ExtensionGalleryService> logger)
{
    private static readonly NuGetFramework Target = NuGetFramework.Parse(ExtensionPackageReader.TargetFramework);

    public PlatformSdkVersion Sdk => sdk;

    /// <summary>Las galerías activas que ve el entorno de la sesión.</summary>
    public Task<IReadOnlyList<PackageFeed>> FeedsAsync(CancellationToken cancellationToken = default) => feeds.ForEnvironmentAsync(session.Current, cancellationToken);

    /// <summary>
    /// Lo que ofrece cada galería del entorno. Una galería que falla no impide ver las demás: su contenido trae el error.
    /// Con <paramref name="refresh"/> se vuelve a leer todo.
    /// </summary>
    public async Task<IReadOnlyList<GalleryFeedContent>> BrowseAsync(bool refresh = false, CancellationToken cancellationToken = default)
    {
        var result = new List<GalleryFeedContent>();
        foreach (var feed in await FeedsAsync(cancellationToken))
            result.Add(await ReadFeedAsync(feed, refresh, cancellationToken));
        return result;
    }

    /// <summary>Las extensiones de una galería (de la memoria, si es reciente).</summary>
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
                    // Solo son extensiones los paquetes que dependen de DotFoundry.Sdk.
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
    /// Un paquete de una galería con todas sus versiones, esté o no en lo que devuelve la búsqueda (un paquete sin la etiqueta
    /// en nuget.org, por ejemplo): se lee directamente por su id. Null si la galería no lo tiene.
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
    /// Descarga la versión (o la compatible más nueva) y la deja como un paquete subido con origen en la galería: se valida en
    /// segundo plano y, si es válida, se instala sola. Rechaza lo que no es una extensión o pide otro SDK (DF0374).
    /// </summary>
    public async Task<ExtensionPackage> InstallAsync(string feedName, string packageId, string? version = null, CancellationToken cancellationToken = default)
    {
        // Antes de descargar nada: solo el superadministrador trae código nuevo al entorno (03/12/2026, S-01).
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
            // Un intento anterior de la misma versión (inválido, fallido o desinstalado) se sustituye por la descarga nueva.
            foreach (var old in same)
                await packages.DeleteAsync(old.SystemId, cancellationToken);
        }

        var bytes = await client.DownloadAsync(feeds.Connection(feed), package.Id, chosen.Version, ExtensionPackageService.MaxPackageSize, cancellationToken);
        using var content = new MemoryStream(bytes, writable: false);
        return await packages.UploadAsync($"{package.Id.ToLowerInvariant()}.{versionText}.nupkg", content, cancellationToken, source: feed.Name, autoInstall: true);
    }

    /// <summary>
    /// Busca en las galerías del entorno una versión compatible más nueva de cada extensión instalada como paquete (en la
    /// galería de la que vino o, si se subió a mano, en cualquiera que la tenga) y lo anota en su fila. Devuelve lo encontrado.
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

    /// <summary>Instala la actualización anotada en un paquete instalado.</summary>
    public async Task<ExtensionPackage> UpdateAsync(Guid packageId, CancellationToken cancellationToken = default)
    {
        // Antes de descargar nada: solo el superadministrador trae código nuevo al entorno (03/12/2026, S-01).
        await packages.RequireAdministratorAsync(cancellationToken);
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        var row = await context.Set<ExtensionPackage>().AsNoTracking().Where(p => p.SystemId == packageId)
            .Select(p => new { p.ExtensionId, p.AvailableVersion, p.AvailableFrom }).FirstAsync(cancellationToken);
        if (row.AvailableVersion is null || row.AvailableFrom is null)
            throw new InvalidOperationException(T("There is no update available for {0}. Check for updates first.", row.ExtensionId));
        return await InstallAsync(row.AvailableFrom, row.ExtensionId, row.AvailableVersion, cancellationToken);
    }

    /// <summary>Las versiones instaladas en el entorno por id de extensión (en minúsculas).</summary>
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

    /// <summary>Interpreta las versiones publicadas: grupo de dependencias más cercano a net10.0 y, en él, la dependencia del SDK.</summary>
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

/// <summary>El job diario que busca actualizaciones de las extensiones instaladas en cada entorno.</summary>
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
