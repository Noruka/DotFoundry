using System.Collections.Concurrent;
using DotFoundry.Data;
using DotFoundry.Runtime.Extensions.Gallery;
using Microsoft.EntityFrameworkCore;
using NuGet.Versioning;

namespace DotFoundry.Runtime.Extensions.Symbols;

/// <summary>Where a package of the symbol feed comes from.</summary>
public enum SymbolPackageKind
{
    /// <summary>An extension package installed in the environment, served as it was installed.</summary>
    Extension,

    /// <summary>A platform package (the SDK, the test kit) at this instance's version, downloaded from nuget.org.</summary>
    Platform,
}

/// <summary>
/// A package of an environment's symbol feed. <paramref name="ShowsCode"/> is false for an extension that declares
/// <c>ShowMyCode = false</c>: the feed serves its reference package (<see cref="ReferencePackage"/>), which has no symbols.
/// </summary>
public sealed record SymbolFeedPackage(string Id, string Version, SymbolPackageKind Kind, string Name, bool HasSymbols, bool ShowsCode = true);

/// <summary>
/// What an environment's symbol feed serves: exactly what runs there, so a developer restores the same versions and
/// debugs against the same symbols. The installed extension packages (with the PDBs they carry, or only their structure
/// when the extension hides its code) and the platform packages an extension references, at the instance's version.
/// Uses the scope's environment.
/// </summary>
public sealed class SymbolFeed(IDbContextFactory<PlatformDbContext> contexts, SymbolFeedOptions options)
{
    /// <summary>The platform packages an extension project references.</summary>
    public static readonly string[] PlatformPackages = [PlatformSdkVersion.PackageId, "DotFoundry.Testing"];

    // What a stored package offers, by package row: the content of an installed row never changes.
    private static readonly ConcurrentDictionary<Guid, (bool HasSymbols, bool HidesCode)> ContentByPackage = new();

    public static string PlatformVersion => PlatformSdkVersion.Current.Version.ToNormalizedString();

    public async Task<IReadOnlyList<SymbolFeedPackage>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var installed = await context.Set<ExtensionPackage>().AsNoTracking()
            .Where(p => p.Status == PackageStatus.Installed)
            .Select(p => new { p.SystemId, p.ExtensionId, p.Name, p.Version })
            .ToListAsync(cancellationToken);
        var packages = new List<SymbolFeedPackage>();
        foreach (var row in installed.OrderBy(p => p.ExtensionId, StringComparer.OrdinalIgnoreCase))
        {
            if (!ContentByPackage.TryGetValue(row.SystemId, out var offered))
            {
                var content = await context.Set<ExtensionPackage>().AsNoTracking().Where(p => p.SystemId == row.SystemId)
                    .Select(p => p.Content).FirstAsync(cancellationToken);
                offered = Describe(content);
                ContentByPackage[row.SystemId] = offered;
            }
            packages.Add(new SymbolFeedPackage(row.ExtensionId, row.Version, SymbolPackageKind.Extension, row.Name,
                offered.HasSymbols && !offered.HidesCode, ShowsCode: !offered.HidesCode));
        }
        packages.AddRange(PlatformPackages.Select(id => new SymbolFeedPackage(id, PlatformVersion, SymbolPackageKind.Platform, id, HasSymbols: true)));
        return packages;
    }

    /// <summary>The versions of a package id (case-insensitive) the feed has.</summary>
    public async Task<IReadOnlyList<string>> VersionsAsync(string id, CancellationToken cancellationToken = default)
        => [.. (await ListAsync(cancellationToken)).Where(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)).Select(p => p.Version)];

    /// <summary>
    /// The <c>.nupkg</c> of an installed extension package, or null if the environment does not have that version. An
    /// extension that hides its code is served as its reference package.
    /// </summary>
    public async Task<byte[]?> ContentAsync(string id, string version, CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var lowerId = id.ToLowerInvariant();
        var candidates = await context.Set<ExtensionPackage>().AsNoTracking()
            .Where(p => p.Status == PackageStatus.Installed && p.ExtensionId.ToLower() == lowerId)
            .Select(p => new { p.Version, p.Content })
            .ToListAsync(cancellationToken);
        var content = candidates.FirstOrDefault(p => SameVersion(p.Version, version))?.Content;
        return content is not null && ReferencePackage.HidesCode(content) ? ReferencePackage.Build(content) : content;
    }

    /// <summary>Where a platform package is downloaded from, or null if the id is not a platform package or the version is not this instance's.</summary>
    public Uri? PlatformPackageAddress(string id, string version)
    {
        var known = PlatformPackages.FirstOrDefault(p => string.Equals(p, id, StringComparison.OrdinalIgnoreCase));
        if (known is null || !SameVersion(version, PlatformVersion))
            return null;
        var lower = known.ToLowerInvariant();
        var normalized = Normalize(PlatformVersion);
        return new Uri(new Uri(options.PlatformPackagesAddress.TrimEnd('/') + "/"), $"{lower}/{normalized}/{lower}.{normalized}.nupkg");
    }

    /// <summary>A version as NuGet writes it in feed addresses: normalized and in lower case.</summary>
    public static string Normalize(string version)
        => (NuGetVersion.TryParse(version, out var parsed) ? parsed.ToNormalizedString() : version).ToLowerInvariant();

    public static bool SameVersion(string a, string b)
        => NuGetVersion.TryParse(a, out var left) && NuGetVersion.TryParse(b, out var right)
            ? left.Equals(right, VersionComparison.Default)
            : string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static (bool HasSymbols, bool HidesCode) Describe(byte[] package)
    {
        try
        {
            var contents = ExtensionPackageReader.Read(package);
            return (contents.WithoutSymbols.Count == 0, ReferencePackage.HidesCode(contents.Assemblies));
        }
        catch (PackageFormatException)
        {
            return (false, false);
        }
    }

    /// <summary>Whether every assembly of a package carries symbols; an unreadable package has none.</summary>
    public static bool HasSymbols(byte[] package)
    {
        try
        {
            return ExtensionPackageReader.Read(package).WithoutSymbols.Count == 0;
        }
        catch (PackageFormatException)
        {
            return false;
        }
    }
}
