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
/// Runs the install and upgrade steps (<see cref="ExtensionLifecycle"/>) and everything else that comes with a new model in
/// an environment: registering recurring jobs and syncing permission sets declared in code.
/// <see cref="ReconcileAsync"/> runs at environment startup and whenever a package is installed or uninstalled; it compares
/// each extension's version with <see cref="InstalledExtension"/> and runs what is due, each step in its own transaction.
/// A failing step leaves the install half done with the error logged and throws; on retry, completed steps are not
/// repeated (installed companies are recorded; upgrades use tags).
/// </summary>
public sealed class ExtensionLifecycleRunner(IServiceScopeFactory scopes, IPermissionSetSync permissionSets, TimeProvider time, ILogger<ExtensionLifecycleRunner> logger)
{
    /// <summary>
    /// Brings the current model's extensions up to date. With <paramref name="tolerant"/> (at environment startup) a failing
    /// step does not stop the others: it is logged, returned in the list and retried on the next startup; without it
    /// (install, uninstall), the first failure throws <see cref="ExtensionLifecycleException"/>.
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

        // Job queue: entries for new [Job(Cron)] jobs (also for new companies), and entries of removed extensions put on hold.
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
                // The whole upgrade runs in one transaction (the environment step, each company's step and the recorded version);
                // if one company fails, none is migrated and the retry starts from scratch.
                await RunUpgradeAsync(runtime, host, factory, lifecycle, extension, from, companies, cancellationToken);
            }
            else
            {
                // Companies created while the extension was not loaded (or a half-finished retry) are installed now.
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
                    // Companies that did finish stay recorded even if another fails: the retry only repeats the pending ones.
                    await MarkCompaniesAsync(factory, extension.Id, done, cancellationToken);
                }
            }
        }
    }

    /// <summary>A new company: the per-company install of every extension in the environment.</summary>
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
                // An extension failing in the new company does not prevent installing the others; it stays unrecorded and is retried
                // at environment startup.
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
        // Job queue entries for per-company [Job(Cron)] jobs, also for the new company.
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
    /// A full upgrade in one unit of work: the environment step, each company's step (switching the context's company and
    /// clearing tracked entities between them) and the new version in <see cref="InstalledExtension"/>.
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
                    // Install and upgrade are system operations: the step and any subscribers it triggers can do anything.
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

    /// <summary>A lifecycle step in its own unit of work, with the company (or none) on the context.</summary>
    private async Task RunAsync(EnvironmentRuntime runtime, IServiceProvider host, IDbContextFactory<PlatformDbContext> factory, LifecycleMetadata lifecycle, string? company,
        Func<ExtensionLifecycle, ExtensionExecution, Task> step, CancellationToken cancellationToken)
    {
        await using var unit = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
        unit.Context.CurrentCompany = company;
        await using var execution = ExtensionExecution.Begin(unit.Context, host, runtime.Services);
        var instance = (ExtensionLifecycle)execution.CreateInstance(lifecycle.ClrType);
                    // Install and upgrade are system operations: the step and any subscribers it triggers can do anything.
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

/// <summary>An extension install or upgrade step failed; the cause is the inner exception.</summary>
public sealed class ExtensionLifecycleException(string extensionId, string? company, Exception inner)
    : Exception($"Install/upgrade of extension '{extensionId}' failed{(company is null ? string.Empty : $" in company '{company}'")}: {inner.GetBaseException().Message}", inner)
{
    public string ExtensionId { get; } = extensionId;
    public string? Company { get; } = company;
}

/// <summary>An extension's upgrade tags, in the step's transaction.</summary>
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
