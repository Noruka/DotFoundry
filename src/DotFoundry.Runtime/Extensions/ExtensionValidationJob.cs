using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime.Extensions;

/// <summary>
/// Hangfire job (queue <c>validation</c>) that validates an uploaded package and stores the report in its row. Runs outside
/// the user's request, on the job server; the extensions page polls the status. The job receives the environment name
/// because jobs have no session: the package lives in that environment's database.
/// </summary>
public sealed class ExtensionValidationJob(EnvironmentRegistry registry, IServiceScopeFactory scopes, ExtensionValidator validator,
    Microsoft.Extensions.Logging.ILogger<ExtensionValidationJob>? logger = null)
{
    public const string Queue = "validation";

    [Queue(Queue), AutomaticRetry(Attempts = 0)]
    public async Task ValidateAsync(string environment, Guid packageId, CancellationToken cancellationToken)
    {
        var runtime = registry.Find(environment);
        if (runtime is null || runtime.IsControlPlane)
            return;
        await using var scope = runtime.CreateScope(scopes);
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        var catalog = runtime.Catalog;
        byte[] content;
        string? consent;
        Dictionary<string, byte[]> installed;
        Dictionary<string, IReadOnlyDictionary<string, string>> installedConsents;
        await using (var context = await factory.CreateDbContextAsync(cancellationToken))
        {
            var package = await context.Set<ExtensionPackage>().FirstOrDefaultAsync(p => p.SystemId == packageId, cancellationToken);
            if (package is null || package.Status is PackageStatus.Installed)
                return;
            package.Status = PackageStatus.Validating;
            await context.SaveChangesAsync(cancellationToken);
            content = package.Content;
            consent = package.LibraryConsent;
            // The installed packages: any that depends on the one being validated is reloaded with it.
            var rows = (await context.Set<ExtensionPackage>().AsNoTracking().Where(p => p.Status == PackageStatus.Installed)
                    .Select(p => new { p.ExtensionId, p.Content, p.LibraryConsent }).ToListAsync(cancellationToken))
                .GroupBy(p => p.ExtensionId, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            installed = rows.ToDictionary(p => p.ExtensionId, p => p.Content, StringComparer.OrdinalIgnoreCase);
            installedConsents = rows.Where(p => p.LibraryConsent is not null)
                .ToDictionary(p => p.ExtensionId, p => LibraryConsent.Hashes(p.LibraryConsent)!, StringComparer.OrdinalIgnoreCase);
        }

        ExtensionValidation result;
        try
        {
            result = await validator.ValidateAsync(content, catalog.Assemblies, new ExtensionValidationOptions
            {
                BuiltIn = catalog.BuiltInExtensions,
                InstalledPackages = installed,
                ConsentedLibraries = LibraryConsent.Hashes(consent),
                InstalledConsents = installedConsents,
                SchemaPlan = runtime.PlanSchemaAsync,
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // An unexpected failure must not leave the package in "Validating" forever: it becomes invalid with the reason.
            result = new ExtensionValidation(false, null, null, null, [$"ERR The validation failed: {ex.GetType().Name}: {ex.Message}"]);
        }

        var install = false;
        await UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var package = await context.Set<ExtensionPackage>().FirstAsync(p => p.SystemId == packageId, cancellationToken);
            package.Status = result.IsValid ? PackageStatus.Valid : result.NeedsConsent ? PackageStatus.NeedsConsent : PackageStatus.Invalid;
            install = result.IsValid && package.AutoInstall;
            package.AutoInstall = false;
            package.Report = result.Report;
            if (result.ExtensionId is not null)
                package.ExtensionId = result.ExtensionId;
            if (result.Name is not null)
                package.Name = result.Name;
        }, cancellationToken);

        // Gallery downloads install automatically only if valid. If the install fails, the package is left Failed with the
        // reason (set by the catalog) and the job is not retried.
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
