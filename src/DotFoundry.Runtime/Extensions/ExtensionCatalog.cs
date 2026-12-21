using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Extensions;

/// <summary>
/// The live extensions of an environment: the system extension, those compiled with the host
/// (<see cref="PlatformOptions.Extensions"/>) and the packages installed in that environment's database, each in its own
/// <see cref="ExtensionLoadContext"/>. There is one catalog per <see cref="EnvironmentRuntime"/>: what a customer installs
/// in their environment is invisible to others. Installing or uninstalling recompiles the <see cref="MetadataModel"/>,
/// syncs the schema (additions only) and swaps it in the environment's <see cref="IMetadataModelProvider"/>; new
/// <c>DbContext</c> instances and the UI see the extension immediately, without a restart.
/// </summary>
public sealed class ExtensionCatalog(IReadOnlyList<Assembly> baseAssemblies, EnvironmentRuntime environment, IServiceScopeFactory scopes, ILogger<ExtensionCatalog> logger)
{
    private IMetadataModelProvider Models => environment.Models;

    private readonly Dictionary<Guid, (ExtensionLoadContext Context, Assembly Assembly)> _loaded = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>The assemblies that make up the model right now.</summary>
    public IReadOnlyList<Assembly> Assemblies
    {
        get
        {
            lock (_loaded)
                return [.. baseAssemblies, .. _loaded.Values.Select(l => l.Assembly)];
        }
    }

    /// <summary>
    /// The control plane holds every organization, environment and the platform jobs: no package is ever uploaded,
    /// installed or loaded there (<c>DF0128</c>), only what the host compiles.
    /// </summary>
    public bool IsControlPlane => environment.IsControlPlane;

    /// <summary>Throws <c>DF0128</c> in the control plane.</summary>
    public void RequirePackagesAllowed()
    {
        if (IsControlPlane)
            throw new InvalidOperationException(T("Extension packages cannot be uploaded, installed or loaded in the Admin center: install them in an environment.")
                + $" ({ExtensionSecurityErrors.ControlPlanePackage})");
    }

    /// <summary>Ids of the extensions compiled with the host (and the system one): a package cannot replace them.</summary>
    public IReadOnlyCollection<string> BuiltInExtensions { get; } =
        baseAssemblies.Select(ExtensionIdOf).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Package ids loaded in this process.</summary>
    public IReadOnlyCollection<Guid> LoadedPackages
    {
        get { lock (_loaded) return [.. _loaded.Keys]; }
    }

    /// <summary>At startup: loads packages with status Installed and applies the resulting model.</summary>
    public async Task LoadInstalledAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var scope = environment.CreateScope(scopes);
            await using var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken);
            _instrumented = await Debugging.DebugMode.ShouldInstrumentAsync(environment, context, scope.ServiceProvider, cancellationToken);
            var installed = await context.Set<ExtensionPackage>().AsNoTracking().Where(p => p.Status == PackageStatus.Installed).OrderBy(p => p.InstalledAt).ToListAsync(cancellationToken);
            if (IsControlPlane && installed.Count > 0)
            {
                foreach (var package in installed)
                {
                    logger.LogError("Package {Package} ({Extension}) is installed in the control plane and is not loaded. ({Code})", package.SystemId, package.ExtensionId, ExtensionSecurityErrors.ControlPlanePackage);
                    await SetStatusAsync(scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(), package.SystemId, PackageStatus.Failed,
                        $"ERR Not loaded: packages never run in the control plane. ({ExtensionSecurityErrors.ControlPlanePackage})", null, cancellationToken);
                }
                return;
            }
            foreach (var package in installed)
            {
                // The extension is now compiled with the host (a custom host referencing it): the host's version wins.
                if (BuiltInExtensions.Contains(package.ExtensionId))
                {
                    logger.LogWarning("Package {Package} ({Extension}) is skipped: the host compiles that extension.", package.SystemId, package.ExtensionId);
                    continue;
                }
                try
                {
                    Load(package);
                    logger.LogInformation("Extension {Extension} {Version} loaded from package {Package}.", package.ExtensionId, package.Version, package.SystemId);
                }
                catch (Exception ex) when (ex is PackageFormatException or BadImageFormatException or FileLoadException)
                {
                    logger.LogError(ex, "Package {Package} ({Extension}) could not be loaded and is skipped.", package.SystemId, package.ExtensionId);
                    // Visible in Extensions: e.g. a package installed before the API scan existed may not pass it.
                    await SetStatusAsync(scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(), package.SystemId, PackageStatus.Failed,
                        "ERR Not loaded at startup: " + ex.Message, null, cancellationToken);
                }
            }
            await SkipUnsatisfiedAsync(scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(), cancellationToken);
            if (installed.Count > 0)
            {
                _reconcile = false;
                try { await ApplyAsync(cancellationToken); }
                finally { _reconcile = true; }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Installs a validated package: loads it, recompiles the model and creates its tables. On failure it is left Failed with the reason.</summary>
    public async Task InstallAsync(Guid packageId, CancellationToken cancellationToken = default)
    {
        RequirePackagesAllowed();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var scope = environment.CreateScope(scopes);
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
            var time = scope.ServiceProvider.GetRequiredService<TimeProvider>();
            await using var context = await factory.CreateDbContextAsync(cancellationToken);
            var package = await context.Set<ExtensionPackage>().AsNoTracking().FirstOrDefaultAsync(p => p.SystemId == packageId, cancellationToken)
                ?? throw new InvalidOperationException($"Package {packageId} does not exist.");
            if (package.Status is not (PackageStatus.Valid or PackageStatus.Failed or PackageStatus.Uninstalled))
                throw new InvalidOperationException(T("Package {0} {1} is {2}; only a validated package can be installed.", package.ExtensionId, package.Version, package.Status));
            // Validated before the host compiled it (a custom host referencing it): the model would contain it twice.
            if (BuiltInExtensions.Contains(package.ExtensionId))
                throw new InvalidOperationException(T("The extension {0} is compiled into the host; it cannot also be installed as a package.", package.ExtensionId));

            // Another version of the same extension is installed: it is replaced in the model (the schema keeps the data).
            var previous = await context.Set<ExtensionPackage>().AsNoTracking()
                .Where(p => p.ExtensionId == package.ExtensionId && p.Status == PackageStatus.Installed && p.SystemId != packageId).ToListAsync(cancellationToken);
            // Unload whatever is in memory for that same extension, including anything no longer marked Installed (e.g. a package
            // deleted from the table while the host was running); otherwise the extension would be compiled twice.
            var unloaded = new List<(Guid Id, ExtensionLoadContext Context, Assembly Assembly)>();
            lock (_loaded)
            {
                foreach (var (id, entry) in _loaded.Where(l => l.Key != packageId && ExtensionIdOf(l.Value.Assembly) == package.ExtensionId).ToList())
                {
                    _loaded.Remove(id);
                    unloaded.Add((id, entry.Context, entry.Assembly));
                }
            }

            // Packages that depend on it (directly or indirectly) were bound to the outgoing assembly: reload them after the new
            // version so they use the new one.
            var dependents = PackageDependentsOf(package.ExtensionId, packageId);
            lock (_loaded)
            {
                foreach (var (id, _, _) in dependents)
                {
                    if (_loaded.Remove(id, out var entry))
                        unloaded.Add((id, entry.Context, entry.Assembly));
                }
            }

            Assembly? loaded = null;
            try
            {
                var assembly = Load(package);
                loaded = assembly;
                var messages = new List<string>();
                if (!ExtensionValidator.CheckVersions(assembly, package.Version, [.. BaseAndLoaded(except: packageId), .. unloaded.Select(u => u.Assembly)], messages))
                    throw new ExtensionVersionException(T("{0} {1} cannot be installed: {2}", package.ExtensionId, package.Version,
                        string.Join(" ", messages.Where(m => m.StartsWith("ERR", StringComparison.Ordinal)).Select(m => m[4..]))));
                foreach (var dependent in await PackagesAsync(factory, dependents.Select(d => d.Id), cancellationToken))
                    Load(dependent);
                // Updating production: copy the database before touching schema and data; without a copy there is no update (DF0388).
                if (previous.Count > 0 && environment.Type == DotFoundry.ControlPlane.EnvironmentType.Production && !environment.IsControlPlane
                    && scope.ServiceProvider.GetService<PlatformOptions>() is { BackupBeforeUpgrade: true }
                    && scope.ServiceProvider.GetService<EnvironmentSnapshots>() is { } snapshots)
                    await snapshots.BackupAsync(environment, $"{package.ExtensionId} {string.Join(", ", previous.Select(p => p.Version))} -> {package.Version}", cancellationToken);
                await ApplyAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                // Any failure (including an unexpected one in extension code) leaves the catalog and the live model as they were:
                // ApplyAsync has already reverted to the previous model.
                lock (_loaded)
                {
                    _loaded.Remove(packageId);
                    foreach (var (id, _, _) in dependents)
                        _loaded.Remove(id);
                    foreach (var (id, loadContext, assembly) in unloaded)
                        _loaded[id] = (loadContext, assembly);
                }
                await SetStatusAsync(factory, packageId, PackageStatus.Failed, "ERR " + ex.Message, null, cancellationToken);
                logger.LogError(ex, "Package {Package} ({Extension}) could not be installed.", packageId, package.ExtensionId);
                Signal(scope.ServiceProvider, Telemetry.TelemetrySignals.InstallFailed, loaded is null ? null : Describe(loaded),
                    $"Installing {package.ExtensionId} {package.Version} failed; the environment kept what it had.", DotFoundry.Telemetry.TelemetrySeverity.Error,
                    new Dictionary<string, string> { ["version"] = package.Version, ["exceptionType"] = ex.GetType().FullName ?? ex.GetType().Name, ["codes"] = Telemetry.ExtensionTelemetry.CodesIn(ex.Message) },
                    new Dictionary<string, string> { ["error.message"] = ex.Message });
                throw;
            }

            var now = time.GetUtcNow();
            foreach (var old in previous)
                await SetStatusAsync(factory, old.SystemId, PackageStatus.Uninstalled, $"OK  Replaced by version {package.Version}.", null, cancellationToken);
            await SetStatusAsync(factory, packageId, PackageStatus.Installed, "OK  Installed.", now, cancellationToken);
            logger.LogInformation("Extension {Extension} {Version} installed.", package.ExtensionId, package.Version);
            var dimensions = new Dictionary<string, string> { ["version"] = package.Version };
            if (previous.Count > 0) dimensions["previousVersion"] = string.Join(",", previous.Select(p => p.Version));
            Signal(scope.ServiceProvider, previous.Count > 0 ? Telemetry.TelemetrySignals.Updated : Telemetry.TelemetrySignals.Installed,
                environment.Models.Current.Extensions.FirstOrDefault(e => string.Equals(e.Id, package.ExtensionId, StringComparison.OrdinalIgnoreCase)),
                previous.Count > 0 ? $"{package.ExtensionId} was updated to {package.Version}." : $"{package.ExtensionId} {package.Version} was installed.",
                DotFoundry.Telemetry.TelemetrySeverity.Information, dimensions, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Removes the extension from the model; its tables and data stay in the database. If another installed extension depends
    /// on it, the call is rejected with the list, unless <paramref name="withDependents"/> is set, which also uninstalls those
    /// (and their dependents, and so on). An extension compiled with the host that depends on it always prevents uninstalling.
    /// Returns the ids of the uninstalled extensions.
    /// </summary>
    public async Task<IReadOnlyList<string>> UninstallAsync(Guid packageId, bool withDependents = false, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            string? extensionId;
            var before = environment.Models.Current;
            lock (_loaded)
                extensionId = _loaded.TryGetValue(packageId, out var entry) ? ExtensionIdOf(entry.Assembly) : null;
            if (extensionId is null)
                return [];

            var builtInDependents = ExtensionGraph.DependentsOf(extensionId, Assemblies).Where(a => baseAssemblies.Contains(a)).Select(a => ExtensionIdOf(a)!).ToList();
            if (builtInDependents.Count > 0)
                throw new InvalidOperationException(T("{0} cannot be uninstalled: {1} depends on it and is compiled into the host.", extensionId, string.Join(", ", builtInDependents)));
            var dependents = PackageDependentsOf(extensionId, packageId);
            if (dependents.Count > 0 && !withDependents)
                throw new InvalidOperationException(T("{0} cannot be uninstalled: {1} depends on it. Uninstall that first, or use \"Uninstall with dependents\".", extensionId, string.Join(", ", dependents.Select(d => d.ExtensionId))));

            var removed = new List<(Guid Id, string ExtensionId, ExtensionLoadContext Context, Assembly Assembly)>();
            lock (_loaded)
            {
                foreach (var (id, dependentId, _) in dependents.Prepend((packageId, extensionId, null!)))
                {
                    if (_loaded.Remove(id, out var entry))
                        removed.Add((id, dependentId, entry.Context, entry.Assembly));
                }
            }
            try
            {
                await ApplyAsync(cancellationToken);
            }
            catch
            {
                lock (_loaded)
                {
                    foreach (var (id, _, context, assembly) in removed)
                        _loaded[id] = (context, assembly);
                }
                throw;
            }
            await using var scope = environment.CreateScope(scopes);
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
            foreach (var (id, dependentId, _, _) in removed)
            {
                var report = id == packageId ? "OK  Uninstalled; its tables keep their data." : $"OK  Uninstalled with {extensionId}, on which it depends; its tables keep their data.";
                await SetStatusAsync(factory, id, PackageStatus.Uninstalled, report, null, cancellationToken);
                logger.LogInformation("Package {Package} ({Extension}) uninstalled.", id, dependentId);
                Signal(scope.ServiceProvider, Telemetry.TelemetrySignals.Uninstalled, before.Extensions.FirstOrDefault(e => e.Id == dependentId),
                    $"{dependentId} was uninstalled.", DotFoundry.Telemetry.TelemetrySeverity.Information, null, null);
            }
            return [.. removed.Select(r => r.ExtensionId)];
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The loaded packages that depend on <paramref name="extensionId"/> (directly or indirectly), excluding
    /// <paramref name="except"/>, in dependency order: first those that only depend on it.
    /// </summary>
    private List<(Guid Id, string ExtensionId, Assembly Assembly)> PackageDependentsOf(string extensionId, Guid except)
    {
        List<(Guid Id, Assembly Assembly)> loaded;
        lock (_loaded)
            loaded = [.. _loaded.Where(l => l.Key != except).Select(l => (l.Key, l.Value.Assembly))];
        var ordered = ExtensionGraph.DependentsOf(extensionId, loaded.Select(l => l.Assembly));
        return [.. ordered.Select(a => loaded.First(l => l.Assembly == a)).Select(l => (l.Id, ExtensionIdOf(l.Assembly)!, l.Assembly))];
    }

    /// <summary>What makes up the model without package <paramref name="except"/>.</summary>
    private IReadOnlyList<Assembly> BaseAndLoaded(Guid except)
    {
        lock (_loaded)
            return [.. baseAssemblies, .. _loaded.Where(l => l.Key != except).Select(l => l.Value.Assembly)];
    }

    private static async Task<List<ExtensionPackage>> PackagesAsync(IDbContextFactory<PlatformDbContext> factory, IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var wanted = ids.ToList();
        if (wanted.Count == 0) return [];
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        var rows = await context.Set<ExtensionPackage>().AsNoTracking().Where(p => wanted.Contains(p.SystemId)).ToListAsync(cancellationToken);
        return [.. wanted.Select(id => rows.First(r => r.SystemId == id))];
    }

    /// <summary>
    /// At startup: a package whose dependency is missing or older than required is not loaded (nor, in turn, its dependents);
    /// it is left <see cref="PackageStatus.Failed"/> with the reason and the environment starts with the rest instead of
    /// stopping on <c>DF0291</c>.
    /// </summary>
    private async Task SkipUnsatisfiedAsync(IDbContextFactory<PlatformDbContext> factory, CancellationToken cancellationToken)
    {
        while (true)
        {
            var assemblies = Assemblies;
            var versions = assemblies.Select(a => (Id: ExtensionIdOf(a), Version: a.GetName().Version ?? new Version(0, 0)))
                .Where(a => a.Id is not null).GroupBy(a => a.Id!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Version, StringComparer.OrdinalIgnoreCase);
            (Guid Id, string Reason)? broken = null;
            lock (_loaded)
            {
                foreach (var (id, entry) in _loaded)
                {
                    var unmet = ExtensionGraph.Dependencies(entry.Assembly)
                        .FirstOrDefault(d => !versions.TryGetValue(d.Id, out var version) || !d.IsSatisfiedBy(version));
                    if (unmet is null) continue;
                    broken = (id, versions.TryGetValue(unmet.Id, out var present)
                        ? $"ERR Not loaded at startup: it needs '{unmet}' and {DotFoundry.Extensions.ExtensionVersion.Format(present)} is installed."
                        : $"ERR Not loaded at startup: it needs '{unmet}', which is not installed.");
                    _loaded.Remove(id);
                    break;
                }
            }
            if (broken is not { } skipped)
                return;
            logger.LogError("Package {Package} is skipped at startup: {Reason}", skipped.Id, skipped.Reason);
            await SetStatusAsync(factory, skipped.Id, PackageStatus.Failed, skipped.Reason, null, cancellationToken);
        }
    }

    /// <summary>Appends a line to the report of the installed package for that extension (if it is a package), without changing its status.</summary>
    public async Task ReportAsync(string extensionId, string line, CancellationToken cancellationToken = default)
    {
        await using var scope = environment.CreateScope(scopes);
        await UnitOfWorkScope.RunAsync(scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(), async context =>
        {
            var row = await context.Set<ExtensionPackage>().FirstOrDefaultAsync(p => p.ExtensionId == extensionId && p.Status == PackageStatus.Installed, cancellationToken);
            if (row is not null)
                row.Report = $"{row.Report}{Environment.NewLine}{line}".Trim();
        }, cancellationToken);
    }

    private ExtensionApiPolicy? _policy;

    /// <summary>The instance's extension API rules (the platform's if none are registered).</summary>
    private ExtensionApiPolicy Policy
    {
        get
        {
            if (_policy is null)
            {
                using var scope = scopes.CreateScope();
                _policy = scope.ServiceProvider.GetService<ExtensionApiPolicy>() ?? ExtensionApiPolicy.Default;
            }
            return _policy;
        }
    }

    /// <summary>Telemetry of an install, update, uninstall or failed install in this environment.</summary>
    private void Signal(IServiceProvider services, string id, ExtensionMetadata? extension, string message, DotFoundry.Telemetry.TelemetrySeverity severity,
        IReadOnlyDictionary<string, string>? dimensions, IReadOnlyDictionary<string, string>? instanceOnly)
        => (services.GetService(typeof(Telemetry.ExtensionTelemetry)) as Telemetry.ExtensionTelemetry)?.Emit(new Telemetry.TelemetryEvent(id, message, severity)
        {
            Extension = extension,
            Dimensions = dimensions,
            InstanceOnly = instanceOnly,
            Origin = new Telemetry.TelemetryOrigin(environment.Name, environment.Type, null, null),
        });

    /// <summary>The extension an assembly declares, for an event about a version that did not reach the model.</summary>
    private static ExtensionMetadata? Describe(Assembly assembly)
    {
        if (assembly.GetCustomAttribute<DotFoundry.Extensions.ExtensionAttribute>() is not { } attribute) return null;
        var endpoint = TelemetryEndpoint.Read(attribute.Telemetry, attribute.TelemetryHeaders, out var headers, out _);
        return new ExtensionMetadata(attribute.Id, attribute.Name ?? attribute.Id, attribute.Schema ?? attribute.Id, assembly.GetName().Version ?? new Version(0, 0), assembly, [])
        {
            Telemetry = endpoint,
            TelemetryHeaders = headers,
        };
    }

    private static string? ExtensionIdOf(Assembly assembly) => assembly.GetCustomAttribute<DotFoundry.Extensions.ExtensionAttribute>()?.Id;

    /// <summary>Whether packages are loaded instrumented for session debugging (<see cref="Debugging.DebugMode"/>).</summary>
    public bool Instrumented => _instrumented;

    private bool _instrumented;

    /// <summary>
    /// Reloads every installed package instrumented or not, as a reinstall would: open pages are asked to reload. Used when
    /// a production environment enters or leaves debug mode.
    /// </summary>
    public async Task SetInstrumentedAsync(bool instrumented, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_instrumented == instrumented)
                return;
            List<(Guid Id, ExtensionLoadContext Context, Assembly Assembly)> previous;
            lock (_loaded)
                previous = [.. _loaded.Select(l => (l.Key, l.Value.Context, l.Value.Assembly))];
            await using var scope = environment.CreateScope(scopes);
            var packages = await PackagesAsync(scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(), previous.Select(p => p.Id), cancellationToken);
            _instrumented = instrumented;
            _reconcile = false;
            try
            {
                lock (_loaded)
                    foreach (var (id, _, _) in previous) _loaded.Remove(id);
                // In install order, so a dependency is loaded before whoever uses it.
                foreach (var package in packages.OrderBy(p => p.InstalledAt))
                    Load(package);
                await ApplyAsync(cancellationToken);
            }
            catch
            {
                _instrumented = !instrumented;
                lock (_loaded)
                {
                    _loaded.Clear();
                    foreach (var (id, context, assembly) in previous) _loaded[id] = (context, assembly);
                }
                throw;
            }
            finally
            {
                _reconcile = true;
            }
            logger.LogInformation("Packages of {Environment} reloaded {Mode}.", environment.Name, instrumented ? "instrumented for debugging" : "without instrumentation");
        }
        finally
        {
            _gate.Release();
        }
    }

    private Assembly Load(ExtensionPackage package)
    {
        var contents = ExtensionPackageReader.Read(package.Content);
        var context = new ExtensionLoadContext($"{package.ExtensionId}:{package.Version}:{package.SystemId:N}", package.ExtensionId, contents.Assemblies, () => Assemblies)
        {
            Symbols = contents.Symbols,
            // An extension that hides its code is never recorded: a session would show its lines and locals.
            Instrument = _instrumented && !DotFoundry.Runtime.Extensions.Symbols.ReferencePackage.HidesCode(contents.Assemblies),
        };
        var assembly = context.LoadExtension(Policy, LibraryConsent.Hashes(package.LibraryConsent));
        DotFoundry.Globalization.Translations.Scope(assembly, environment.Name);
        if (context.Instrumentation is { Skipped.Count: > 0 } instrumentation)
            logger.LogWarning("Package {Package} ({Extension}) cannot be debugged: {Assemblies}. ({Code})", package.SystemId, package.ExtensionId,
                string.Join("; ", instrumentation.Skipped), Debugging.DebugErrors.NotInstrumented);
        lock (_loaded)
            _loaded[package.SystemId] = (context, assembly);
        return assembly;
    }

    /// <summary>
    /// Compiles the model from what is loaded, publishes it (with the extension services) and syncs the schema; if the
    /// schema sync fails, reverts to the previous model. Then the install or upgrade steps of whatever is new run, its jobs
    /// are registered and its permission sets synced (<see cref="Extensibility.ExtensionLifecycleRunner"/>).
    /// </summary>
    private async Task ApplyAsync(CancellationToken cancellationToken)
    {
        var previous = Models.Current;
        var model = MetadataCompiler.Compile(Assemblies);
        Storage.FileStores? stores;
        using (var lookup = scopes.CreateScope())
            stores = lookup.ServiceProvider.GetService<Storage.FileStores>();
        // Files must never become unreachable: a store in use stays installed until its files are migrated elsewhere.
        if (_reconcile && stores is not null)
            await stores.EnsureAvailableAsync(environment, model, cancellationToken);
        await environment.ReplaceModelAsync(model);
        try
        {
            await using var scope = environment.CreateScope(scopes);
            var report = await scope.ServiceProvider.GetRequiredService<SchemaSynchronizer>().SynchronizeAsync(cancellationToken: cancellationToken);
            logger.LogInformation("Model replaced ({Extensions} extension(s), {Tables} table(s)); {Statements} schema statement(s) applied.", model.Extensions.Count, model.Tables.Count, report.Statements.Count);
        }
        catch
        {
            await environment.ReplaceModelAsync(previous);
            throw;
        }
        if (_reconcile)
        {
            try
            {
                await using var scope = environment.CreateScope(scopes);
                await scope.ServiceProvider.GetRequiredService<Extensibility.ExtensionLifecycleRunner>().ReconcileAsync(environment, cancellationToken);
            }
            catch
            {
                // A failing install step must not leave published a version that is not officially installed: sessions go back to
                // the previous model. The added schema stays (it only contains additions).
                await environment.ReplaceModelAsync(previous);
                throw;
            }
            if (stores is not null)
                await stores.SyncAsync(environment, cancellationToken);
        }
    }

    // At startup the environment reconciles only once, at the end (after loading the installed packages).
    private bool _reconcile = true;

    private static async Task SetStatusAsync(IDbContextFactory<PlatformDbContext> factory, Guid packageId, PackageStatus status, string? report, DateTimeOffset? installedAt, CancellationToken cancellationToken)
    {
        await UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var row = await context.Set<ExtensionPackage>().FirstAsync(p => p.SystemId == packageId, cancellationToken);
            row.Status = status;
            if (report is not null)
                row.Report = status is PackageStatus.Installed or PackageStatus.Failed ? $"{row.Report}{Environment.NewLine}{report}".Trim() : report;
            if (installedAt is not null)
                row.InstalledAt = installedAt;
            // The recorded update was for the installed version: once it no longer is (or is reinstalled), it is checked again.
            row.AvailableVersion = null;
            row.AvailableFrom = null;
        }, cancellationToken);
    }
}

/// <summary>A package that breaks the version rules on install (outdated dependency, downgrade…).</summary>
public sealed class ExtensionVersionException(string message) : InvalidOperationException(message);
