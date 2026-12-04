using Hangfire;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Extensions;

/// <summary>
/// Lo que hace la pantalla de extensiones: subir un <c>.nupkg</c> (se guarda y se encola su validación), listar los
/// paquetes, volver a validar, instalar, desinstalar y borrar.
/// </summary>
/// <remarks>
/// Una extensión es código que corre con los derechos del proceso, así que todo lo que lleva código nuevo al entorno o lo
/// cambia (subir, validar, instalar, desinstalar, borrar) es solo del superadministrador de la instancia (03/12/2026,
/// auditoría S-01 y S-14: ni técnicos ni propietarios de organización); los propietarios ven la lista. Los procesos del
/// sistema (la validación en segundo plano, la instalación automática de la galería) actúan como superadministrador.
/// </remarks>
public sealed class ExtensionPackageService(IDbContextFactory<PlatformDbContext> factory, IBackgroundJobClient jobs, ExtensionCatalog catalog, DotFoundry.Extensions.ITenantContext tenant, TimeProvider time,
    IServiceProvider? services = null, Environments.IAdminCenterAccess? access = null, DotFoundry.Extensions.ICurrentUser? user = null)
{
    /// <summary>Lanza <see cref="DotFoundry.Security.PermissionDeniedException"/> (<c>DF0120</c>) si quien actúa no es superadministrador.</summary>
    public async Task RequireAdministratorAsync(CancellationToken cancellationToken = default)
    {
        if (access is null || user is null) return;
        if ((await access.ScopeAsync(user, cancellationToken)).Level != Environments.AdminCenterLevel.Super)
            throw new DotFoundry.Security.PermissionDeniedException(T("Only platform administrators upload, validate, install, update or remove extensions: an extension is code that runs with the rights of the platform.")
                + $" ({ExtensionSecurityErrors.AdministratorsOnly})");
    }

    /// <summary>Tamaño máximo de un paquete.</summary>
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
                SystemCreatedAt = p.SystemCreatedAt, SystemModifiedAt = p.SystemModifiedAt,
            })
            .OrderByDescending(p => p.UploadedAt).ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Guarda el paquete con lo que dice su nuspec y encola la validación. Un archivo que no es un paquete se rechaza aquí.
    /// <paramref name="source"/> es la galería de la que se descargó y <paramref name="autoInstall"/> lo instala en cuanto
    /// la validación lo da por válido (03/12/2026).
    /// </summary>
    public async Task<ExtensionPackage> UploadAsync(string fileName, Stream content, CancellationToken cancellationToken = default, string? source = null, bool autoInstall = false)
    {
        await RequireAdministratorAsync(cancellationToken);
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
            // Volver a validar a mano no instala: la instalación automática es solo la de la descarga de la galería.
            package.AutoInstall = false;
        }, cancellationToken);
        jobs.Enqueue<ExtensionValidationJob>(job => job.ValidateAsync(tenant.TenantId, packageId, CancellationToken.None));
    }

    /// <summary>Instala un paquete validado y, con licenciamiento, pide la comprobación de licencias del entorno.</summary>
    public async Task InstallAsync(Guid packageId, CancellationToken cancellationToken = default)
    {
        await RequireAdministratorAsync(cancellationToken);
        await catalog.InstallAsync(packageId, cancellationToken);
        if (services is not null) Licensing.LicenseHeartbeat.Enqueue(services, tenant.TenantId);
    }

    /// <summary>Desinstala; con <paramref name="withDependents"/>, también las extensiones que dependen de esta. Devuelve los ids desinstalados.</summary>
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
