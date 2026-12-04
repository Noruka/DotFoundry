using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Security;

namespace DotFoundry.Runtime.Extensibility;

/// <summary>
/// Ejecuta los pasos de instalación y actualización (<see cref="ExtensionLifecycle"/>) y lo demás que acompaña a un
/// modelo nuevo en un entorno: registrar los jobs recurrentes y sincronizar los conjuntos de permisos declarados en código.
/// <see cref="ReconcileAsync"/> corre al arrancar el entorno y cada vez que se instala o desinstala un paquete; compara la
/// versión de cada extensión con <see cref="InstalledExtension"/> y ejecuta lo que toque, cada paso en su propia
/// transacción. Un paso que falla deja la instalación a medias con el error en el registro y lanza; al reintentar, los
/// pasos ya hechos no se repiten (las empresas instaladas se anotan; los upgrades usan etiquetas).
/// </summary>
public sealed class ExtensionLifecycleRunner(IServiceScopeFactory scopes, IPermissionSetSync permissionSets, TimeProvider time, ILogger<ExtensionLifecycleRunner> logger)
{
    /// <summary>
    /// Pone al día las extensiones del modelo vigente. Con <paramref name="tolerant"/> (al arrancar un entorno, 03/12/2026) un
    /// paso que falla no detiene a las demás: se registra, se devuelve en la lista y se reintenta en el siguiente arranque;
    /// sin él (instalar, desinstalar), el primer fallo lanza <see cref="ExtensionLifecycleException"/>.
    /// </summary>
    public async Task<IReadOnlyList<ExtensionLifecycleException>> ReconcileAsync(EnvironmentRuntime runtime, CancellationToken cancellationToken = default, bool tolerant = false)
    {
        var failures = new List<ExtensionLifecycleException>();
        var model = runtime.Models.Current;
        await using var scope = runtime.CreateScope(scopes);
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();

        List<InstalledExtension> installed;
        List<string> companies;
        await using (var context = await factory.CreateDbContextAsync(cancellationToken))
        {
            installed = await context.Set<InstalledExtension>().AsNoTracking().ToListAsync(cancellationToken);
            companies = await context.Set<Company>().AsNoTracking().OrderBy(c => c.Name).Select(c => c.Name).ToListAsync(cancellationToken);
        }

        foreach (var extension in model.Extensions)
        {
            try
            {
                await ReconcileOneAsync(runtime, scope.ServiceProvider, factory, model, extension, installed, companies, cancellationToken);
            }
            catch (ExtensionLifecycleException e) when (tolerant)
            {
                failures.Add(e);
            }
        }

        // Cola de trabajos (03/12/2026): las entradas de los [Job(Cron)] nuevos (también por empresa nueva) y en espera las
        // de las extensiones que ya no están.
        await JobQueue.JobQueueSeeder.SyncAsync(factory, model, companies, time.GetUtcNow(), cancellationToken);
        await permissionSets.SyncAsync(model.PermissionSets, cancellationToken);
        return failures;
    }

    private async Task ReconcileOneAsync(EnvironmentRuntime runtime, IServiceProvider host, IDbContextFactory<PlatformDbContext> factory, MetadataModel model,
        ExtensionMetadata extension, List<InstalledExtension> installed, List<string> companies, CancellationToken cancellationToken)
    {
        {
            var row = installed.FirstOrDefault(i => i.ExtensionId == extension.Id);
            var lifecycle = model.Lifecycles.FirstOrDefault(l => l.Extension.Id == extension.Id);
            if (row is null)
            {
                logger.LogInformation("Installing extension {Extension} {Version} in {Environment}.", extension.Id, extension.Version, runtime.Name);
                if (lifecycle is not null)
                    await RunAsync(runtime, host, factory, lifecycle, null, (l, c) => l.OnInstallAsync(new LifecycleContext(c.Data, null, extension.Version, cancellationToken)), cancellationToken);
                var done = new List<string>();
                foreach (var company in companies)
                {
                    if (lifecycle is not null)
                        await RunAsync(runtime, host, factory, lifecycle, company, (l, c) => l.OnInstallPerCompanyAsync(new LifecycleContext(c.Data, company, extension.Version, cancellationToken)), cancellationToken);
                    done.Add(company);
                }
                await UnitOfWorkScope.RunAsync(factory, context =>
                {
                    context.Add(new InstalledExtension { ExtensionId = extension.Id, Version = extension.Version.ToString(), InstalledAt = time.GetUtcNow(), InstalledCompanies = string.Join("|", done) });
                    return Task.CompletedTask;
                }, cancellationToken);
                return;
            }

            var from = Version.TryParse(row.Version, out var parsed) ? parsed : new Version(0, 0);
            if (extension.Version > from)
            {
                logger.LogInformation("Upgrading extension {Extension} from {From} to {To} in {Environment}.", extension.Id, from, extension.Version, runtime.Name);
                // Todo el upgrade en una sola transacción (03/12/2026): el paso del entorno, el de cada empresa y la versión
                // anotada; si una empresa falla, ninguna queda migrada y el reintento empieza de cero.
                await RunUpgradeAsync(runtime, host, factory, lifecycle, extension, from, companies, cancellationToken);
            }
            else
            {
                // Empresas creadas mientras la extensión no estaba cargada (o un reintento a medias): se instalan ahora.
                var done = row.InstalledCompanies.Split('|', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
                var missing = companies.Where(c => !done.Contains(c)).ToList();
                if (missing.Count == 0) return;
                try
                {
                    foreach (var company in missing)
                    {
                        if (lifecycle is not null)
                            await RunAsync(runtime, host, factory, lifecycle, company, (l, c) => l.OnInstallPerCompanyAsync(new LifecycleContext(c.Data, company, extension.Version, cancellationToken)), cancellationToken);
                        done.Add(company);
                    }
                }
                finally
                {
                    // Las que sí terminaron quedan anotadas aunque otra falle: el reintento solo repite las pendientes.
                    await MarkCompaniesAsync(factory, extension.Id, done, cancellationToken);
                }
            }
        }
    }

    /// <summary>Una empresa nueva: la instalación por empresa de todas las extensiones del entorno.</summary>
    public async Task CompanyCreatedAsync(EnvironmentRuntime runtime, string company, CancellationToken cancellationToken = default)
    {
        var model = runtime.Models.Current;
        await using var scope = runtime.CreateScope(scopes);
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        ExtensionLifecycleException? first = null;
        foreach (var extension in model.Extensions)
        {
            var lifecycle = model.Lifecycles.FirstOrDefault(l => l.Extension.Id == extension.Id);
            try
            {
                if (lifecycle is not null)
                    await RunAsync(runtime, scope.ServiceProvider, factory, lifecycle, company, (l, c) => l.OnInstallPerCompanyAsync(new LifecycleContext(c.Data, company, extension.Version, cancellationToken)), cancellationToken);
            }
            catch (ExtensionLifecycleException e)
            {
                // Una extensión que falla en la empresa nueva no impide instalar las demás; queda sin anotar y se reintenta
                // al arrancar el entorno (03/12/2026).
                first ??= e;
                continue;
            }
            await UnitOfWorkScope.RunAsync(factory, async context =>
            {
                var row = await context.Set<InstalledExtension>().FirstOrDefaultAsync(i => i.ExtensionId == extension.Id, cancellationToken);
                if (row is null) return;
                var done = row.InstalledCompanies.Split('|', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
                done.Add(company);
                row.InstalledCompanies = string.Join("|", done.Order(StringComparer.Ordinal));
            }, cancellationToken);
        }
        // Las entradas de la cola de los [Job(Cron)] por empresa, también para la empresa nueva (03/12/2026).
        await JobQueue.JobQueueSeeder.SyncAsync(factory, model, [company], time.GetUtcNow(), cancellationToken);
        if (first is not null)
            throw first;
    }

    private static Task MarkCompaniesAsync(IDbContextFactory<PlatformDbContext> factory, string extensionId, HashSet<string> done, CancellationToken cancellationToken)
        => UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var row = await context.Set<InstalledExtension>().FirstAsync(i => i.ExtensionId == extensionId, cancellationToken);
            row.InstalledCompanies = string.Join("|", done.Order(StringComparer.Ordinal));
        }, cancellationToken);

    /// <summary>
    /// Un upgrade completo en una unidad de trabajo: el paso del entorno, el de cada empresa (cambiando la empresa del
    /// contexto y vaciando lo rastreado entre una y otra) y la versión nueva en <see cref="InstalledExtension"/>.
    /// </summary>
    private async Task RunUpgradeAsync(EnvironmentRuntime runtime, IServiceProvider host, IDbContextFactory<PlatformDbContext> factory, LifecycleMetadata? lifecycle,
        ExtensionMetadata extension, Version from, IReadOnlyList<string> companies, CancellationToken cancellationToken)
    {
        await using var unit = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
        string? company = null;
        try
        {
            if (lifecycle is not null)
            {
                foreach (var target in companies.Prepend(null))
                {
                    company = target;
                    unit.Context.ChangeTracker.Clear();
                    unit.Context.CurrentCompany = target;
                    await using var execution = ExtensionExecution.Begin(unit.Context, host, runtime.Services);
                    var instance = (ExtensionLifecycle)execution.CreateInstance(lifecycle.ClrType);
                    // Instalar y actualizar es cosa del sistema: el paso y los suscriptores que dispare lo pueden todo (03/12/2026).
                    using var system = execution.EnterSystem();
                    var context = new UpgradeContext(execution.Data, target, extension.Version, from, new UpgradeTags(execution.Db, extension.Id, time), cancellationToken);
                    await (target is null ? instance.OnUpgradeAsync(context) : instance.OnUpgradePerCompanyAsync(context));
                    await unit.Context.SaveChangesAsync(cancellationToken);
                }
            }
            company = null;
            unit.Context.ChangeTracker.Clear();
            unit.Context.CurrentCompany = null;
            var current = await unit.Context.Set<InstalledExtension>().FirstAsync(i => i.ExtensionId == extension.Id, cancellationToken);
            current.Version = extension.Version.ToString();
            current.UpgradedAt = time.GetUtcNow();
            await unit.CompleteAsync(cancellationToken);
        }
        catch (Exception e) when (e is not ExtensionLifecycleException)
        {
            logger.LogError(e, "Upgrade of {Extension} failed in {Environment}/{Company}; nothing was applied.", extension.Id, runtime.Name, company ?? "(environment)");
            throw new ExtensionLifecycleException(extension.Id, company, e);
        }
    }

    /// <summary>Un paso del ciclo de vida en su propia unidad de trabajo, con la empresa (o ninguna) en el contexto.</summary>
    private async Task RunAsync(EnvironmentRuntime runtime, IServiceProvider host, IDbContextFactory<PlatformDbContext> factory, LifecycleMetadata lifecycle, string? company,
        Func<ExtensionLifecycle, ExtensionExecution, Task> step, CancellationToken cancellationToken)
    {
        await using var unit = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
        unit.Context.CurrentCompany = company;
        await using var execution = ExtensionExecution.Begin(unit.Context, host, runtime.Services);
        var instance = (ExtensionLifecycle)execution.CreateInstance(lifecycle.ClrType);
                    // Instalar y actualizar es cosa del sistema: el paso y los suscriptores que dispare lo pueden todo (03/12/2026).
                    using var system = execution.EnterSystem();
        try
        {
            await step(instance, execution);
            await unit.CompleteAsync(cancellationToken);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Install/upgrade step of {Extension} failed in {Environment}/{Company}.", lifecycle.Extension.Id, runtime.Name, company ?? "(environment)");
            throw new ExtensionLifecycleException(lifecycle.Extension.Id, company, e);
        }
    }
}

/// <summary>Un paso de instalación o actualización de una extensión falló; la causa va dentro.</summary>
public sealed class ExtensionLifecycleException(string extensionId, string? company, Exception inner)
    : Exception($"Install/upgrade of extension '{extensionId}' failed{(company is null ? string.Empty : $" in company '{company}'")}: {inner.GetBaseException().Message}", inner)
{
    public string ExtensionId { get; } = extensionId;
    public string? Company { get; } = company;
}

/// <summary>Las etiquetas de upgrade de una extensión, en la transacción del paso.</summary>
internal sealed class UpgradeTags(PlatformDbContext context, string extensionId, TimeProvider time) : IUpgradeTags
{
    public Task<bool> HasAsync(string tag, string? company, CancellationToken cancellationToken = default)
        => context.Set<UpgradeTag>().AnyAsync(t => t.ExtensionId == extensionId && t.Tag == tag && t.Company == company, cancellationToken);

    public async Task SetAsync(string tag, string? company, CancellationToken cancellationToken = default)
    {
        if (await HasAsync(tag, company, cancellationToken)) return;
        context.Add(new UpgradeTag { ExtensionId = extensionId, Tag = tag, Company = company, SetAt = time.GetUtcNow() });
        await context.SaveChangesAsync(cancellationToken);
    }
}
