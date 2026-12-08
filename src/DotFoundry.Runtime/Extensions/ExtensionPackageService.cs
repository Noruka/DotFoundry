using Hangfire;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Extensions;

/// <summary>
/// What the extensions page does: upload a <c>.nupkg</c> (stored, with its validation enqueued), list packages,
/// revalidate, install, uninstall and delete.
/// </summary>
/// <remarks>
/// An extension is code that runs with the process's rights, so everything that brings new code into the environment or
/// changes it (upload, validate, install, uninstall, delete) is restricted to the instance's super administrator (not
/// technicians or organization owners); owners can see the list. System processes (background validation, automatic
/// install from a gallery) act as super administrator.
/// </remarks>
public sealed class ExtensionPackageService(IDbContextFactory<PlatformDbContext> factory, IBackgroundJobClient jobs, ExtensionCatalog catalog, DotFoundry.Extensions.ITenantContext tenant, TimeProvider time,
    IServiceProvider? services = null, Environments.IAdminCenterAccess? access = null, DotFoundry.Extensions.ICurrentUser? user = null)
{
    /// <summary>Throws <see cref="DotFoundry.Security.PermissionDeniedException"/> (<c>DF0120</c>) if the acting user is not a super administrator.</summary>
    public async Task RequireAdministratorAsync(CancellationToken cancellationToken = default)
    {
        if (access is null || user is null) return;
        if ((await access.ScopeAsync(user, cancellationToken)).Level != Environments.AdminCenterLevel.Super)
            throw new DotFoundry.Security.PermissionDeniedException(T("Only platform administrators upload, validate, install, update or remove extensions: an extension is code that runs with the rights of the platform.")
                + $" ({ExtensionSecurityErrors.AdministratorsOnly})");
    }

    /// <summary>Maximum package size.</summary>
    public const long MaxPackageSize = 32 * 1024 * 1024;

    public async Task<IReadOnlyList<ExtensionPackage>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        return await context.Set<ExtensionPackage>().AsNoTracking()
            .Select(p => new ExtensionPackage
            {
                SystemId = p.SystemId, ExtensionId = p.ExtensionId, Name = p.Name, Version = p.Version, FileName = p.FileName,
                Status = p.Status, Report = p.Report, UploadedAt = p.UploadedAt, InstalledAt = p.InstalledAt,
                Source = p.Source, AutoInstall = p.AutoInstall, AvailableVersion = p.AvailableVersion, AvailableFrom = p.AvailableFrom, UpdateCheckedAt = p.UpdateCheckedAt,
                LibraryConsent = p.LibraryConsent, ConsentedBy = p.ConsentedBy, ConsentedAt = p.ConsentedAt,
                SystemCreatedAt = p.SystemCreatedAt, SystemModifiedAt = p.SystemModifiedAt,
            })
            .OrderByDescending(p => p.UploadedAt).ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Stores the package with what its nuspec says and enqueues validation. A file that is not a package is rejected here.
    /// <paramref name="source"/> is the gallery it was downloaded from and <paramref name="autoInstall"/> installs it as soon
    /// as validation accepts it.
    /// </summary>
    public async Task<ExtensionPackage> UploadAsync(string fileName, Stream content, CancellationToken cancellationToken = default, string? source = null, bool autoInstall = false)
    {
        await RequireAdministratorAsync(cancellationToken);
        catalog.RequirePackagesAllowed();
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        if (buffer.Length > MaxPackageSize)
            throw new PackageFormatException(T("The package exceeds {0} MB.", MaxPackageSize / 1024 / 1024));
        var bytes = buffer.ToArray();
        var manifest = ExtensionPackageReader.Read(bytes).Manifest;

        var package = new ExtensionPackage
        {
            ExtensionId = manifest.Id,
            Name = manifest.Id,
            Version = manifest.Version,
            FileName = Path.GetFileName(fileName),
            Content = bytes,
            Status = PackageStatus.Uploaded,
            UploadedAt = time.GetUtcNow(),
            Source = source,
            AutoInstall = autoInstall,
        };
        await UnitOfWorkScope.RunAsync(factory, context =>
        {
            context.Add(package);
            return Task.CompletedTask;
        }, cancellationToken);
        jobs.Enqueue<ExtensionValidationJob>(job => job.ValidateAsync(tenant.TenantId, package.SystemId, CancellationToken.None));
        return package;
    }

    public async Task RevalidateAsync(Guid packageId, CancellationToken cancellationToken = default)
    {
        await RequireAdministratorAsync(cancellationToken);
        await UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var package = await context.Set<ExtensionPackage>().FirstAsync(p => p.SystemId == packageId, cancellationToken);
            if (package.Status == PackageStatus.Installed)
                throw new InvalidOperationException(T("An installed package is not validated again; upload a new version."));
            package.Status = PackageStatus.Uploaded;
            package.Report = null;
            // A manual revalidation does not install: automatic install only applies to gallery downloads.
            package.AutoInstall = false;
        }, cancellationToken);
        jobs.Enqueue<ExtensionValidationJob>(job => job.ValidateAsync(tenant.TenantId, packageId, CancellationToken.None));
    }

    /// <summary>
    /// Records platform staff's consent to every bundled library the last validation flagged (name, SHA-256 and findings,
    /// who and when) for this package version, and validates again with it. The extension's own assembly and references
    /// to platform internals are never consentable: validation keeps rejecting them.
    /// </summary>
    public async Task ConsentToLibrariesAsync(Guid packageId, ExtensionValidator validator, CancellationToken cancellationToken = default)
    {
        await RequireAdministratorAsync(cancellationToken);
        await UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var package = await context.Set<ExtensionPackage>().FirstAsync(p => p.SystemId == packageId, cancellationToken);
            if (package.Status != PackageStatus.NeedsConsent)
                throw new InvalidOperationException(T("Only a package waiting for consent to its libraries can be consented to."));
            var contents = ExtensionPackageReader.Read(package.Content);
            var already = LibraryConsent.Hashes(package.LibraryConsent);
            var findings = AssemblyInspector.Inspect(contents.Assemblies, shared: ExtensionLoadContext.IsShared, policy: validator.Policy, consented: already)
                .Where(f => f.Code == ExtensionSecurityErrors.ForbiddenApi).ToList();
            if (findings.Any(f => !f.Consentable))
                throw new InvalidOperationException(T("The package itself uses APIs that are not available to extensions; only bundled libraries can be consented to."));
            var libraries = LibraryConsent.Read(package.LibraryConsent).ToList();
            libraries.AddRange(findings.GroupBy(f => f.Assembly, StringComparer.OrdinalIgnoreCase)
                .Select(g => new LibraryConsent(g.Key, AssemblyInspector.Sha256(contents.Assemblies[g.Key]), [.. g.Select(f => f.Message)])));
            package.LibraryConsent = LibraryConsent.Write(libraries);
            package.ConsentedBy = user?.DisplayName;
            package.ConsentedAt = time.GetUtcNow();
            package.Status = PackageStatus.Uploaded;
            package.AutoInstall = false;
        }, cancellationToken);
        jobs.Enqueue<ExtensionValidationJob>(job => job.ValidateAsync(tenant.TenantId, packageId, CancellationToken.None));
    }

    /// <summary>Installs a validated package and, with licensing, requests the environment's license check.</summary>
    public async Task InstallAsync(Guid packageId, CancellationToken cancellationToken = default)
    {
        await RequireAdministratorAsync(cancellationToken);
        await catalog.InstallAsync(packageId, cancellationToken);
        if (services is not null) Licensing.LicenseHeartbeat.Enqueue(services, tenant.TenantId);
    }

    /// <summary>Uninstalls; with <paramref name="withDependents"/>, also the extensions that depend on it. Returns the uninstalled ids.</summary>
    public async Task<IReadOnlyList<string>> UninstallAsync(Guid packageId, bool withDependents = false, CancellationToken cancellationToken = default)
    {
        await RequireAdministratorAsync(cancellationToken);
        var removed = await catalog.UninstallAsync(packageId, withDependents, cancellationToken);
        if (services is not null) Licensing.LicenseHeartbeat.Enqueue(services, tenant.TenantId);
        return removed;
    }

    public async Task DeleteAsync(Guid packageId, CancellationToken cancellationToken = default)
    {
        await RequireAdministratorAsync(cancellationToken);
        await UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var package = await context.Set<ExtensionPackage>().FirstAsync(p => p.SystemId == packageId, cancellationToken);
            if (package.Status == PackageStatus.Installed)
                throw new InvalidOperationException(T("Uninstall the package before deleting it."));
            context.Remove(package);
        }, cancellationToken);
    }
}
