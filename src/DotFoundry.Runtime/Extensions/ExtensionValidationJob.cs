using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime.Extensions;

/// <summary>
/// Job de Hangfire (cola <c>validation</c>) que valida un paquete subido y deja el informe en su fila. Corre fuera de la
/// petición del usuario, en el servidor de jobs; la pantalla de extensiones consulta el estado. El job recibe el nombre
/// del entorno porque los jobs no tienen sesión: el paquete está en la base de datos de ese entorno.
/// </summary>
public sealed class ExtensionValidationJob(EnvironmentRegistry registry, IServiceScopeFactory scopes, ExtensionValidator validator,
    Microsoft.Extensions.Logging.ILogger<ExtensionValidationJob>? logger = null)
{
    public const string Queue = "validation";

    [Queue(Queue), AutomaticRetry(Attempts = 0)]
    public async Task ValidateAsync(string environment, Guid packageId, CancellationToken cancellationToken)
    {
        var runtime = registry.Find(environment);
        if (runtime is null)
            return;
        await using var scope = runtime.CreateScope(scopes);
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        var catalog = runtime.Catalog;
        byte[] content;
        Dictionary<string, byte[]> installed;
        await using (var context = await factory.CreateDbContextAsync(cancellationToken))
        {
            var package = await context.Set<ExtensionPackage>().FirstOrDefaultAsync(p => p.SystemId == packageId, cancellationToken);
            if (package is null || package.Status is PackageStatus.Installed)
                return;
            package.Status = PackageStatus.Validating;
            await context.SaveChangesAsync(cancellationToken);
            content = package.Content;
            // Los paquetes instalados: si alguno depende del que se valida, se vuelve a cargar con él.
            installed = (await context.Set<ExtensionPackage>().AsNoTracking().Where(p => p.Status == PackageStatus.Installed)
                    .Select(p => new { p.ExtensionId, p.Content }).ToListAsync(cancellationToken))
                .GroupBy(p => p.ExtensionId, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Content, StringComparer.OrdinalIgnoreCase);
        }

        ExtensionValidation result;
        try
        {
            result = await validator.ValidateAsync(content, catalog.Assemblies, new ExtensionValidationOptions
            {
                BuiltIn = catalog.BuiltInExtensions,
                InstalledPackages = installed,
                SchemaPlan = runtime.PlanSchemaAsync,
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Un fallo que el validador no esperaba no deja el paquete en «Validating» para siempre: queda inválido con el motivo.
            result = new ExtensionValidation(false, null, null, null, [$"ERR The validation failed: {ex.GetType().Name}: {ex.Message}"]);
        }

        var install = false;
        await UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var package = await context.Set<ExtensionPackage>().FirstAsync(p => p.SystemId == packageId, cancellationToken);
            package.Status = result.IsValid ? PackageStatus.Valid : PackageStatus.Invalid;
            install = result.IsValid && package.AutoInstall;
            package.AutoInstall = false;
            package.Report = result.Report;
            if (result.ExtensionId is not null)
                package.ExtensionId = result.ExtensionId;
            if (result.Name is not null)
                package.Name = result.Name;
        }, cancellationToken);

        // Lo descargado de una galería se instala solo si es válido (03/12/2026). Si la instalación falla, el paquete queda
        // en Failed con el motivo (lo deja el catálogo) y el job no se repite.
        if (install)
        {
            try
            {
                await scope.ServiceProvider.GetRequiredService<ExtensionPackageService>().InstallAsync(packageId, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogWarning(ex, "Package {Package} was valid but could not be installed.", packageId);
            }
        }
    }
}
