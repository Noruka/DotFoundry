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
/// Las extensiones vivas de un entorno: la de sistema, las compiladas con el host (<see cref="PlatformOptions.Extensions"/>) y
/// los paquetes instalados en la base de datos de ese entorno, cada uno en su <see cref="ExtensionLoadContext"/>. Hay un
/// catálogo por <see cref="EnvironmentRuntime"/>: lo que un cliente instala en su entorno no lo ve otro. Instalar o
/// desinstalar recompila el <see cref="MetadataModel"/>, sincroniza el esquema (solo añadidos) y lo intercambia en el
/// <see cref="IMetadataModelProvider"/> del entorno; los <c>DbContext</c> nuevos y la UI ven la extensión al instante, sin reiniciar.
/// </summary>
public sealed class ExtensionCatalog(IReadOnlyList<Assembly> baseAssemblies, EnvironmentRuntime environment, IServiceScopeFactory scopes, ILogger<ExtensionCatalog> logger)
{
    private IMetadataModelProvider Models => environment.Models;

    private readonly Dictionary<Guid, (ExtensionLoadContext Context, Assembly Assembly)> _loaded = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Los ensamblados que forman el modelo ahora mismo.</summary>
    public IReadOnlyList<Assembly> Assemblies
    {
        get
        {
            lock (_loaded)
                return [.. baseAssemblies, .. _loaded.Values.Select(l => l.Assembly)];
        }
    }

    /// <summary>Ids de las extensiones compiladas con el host (y la de sistema): un paquete no las sustituye.</summary>
    public IReadOnlyCollection<string> BuiltInExtensions { get; } =
        baseAssemblies.Select(ExtensionIdOf).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Ids de paquete cargados en este proceso.</summary>
    public IReadOnlyCollection<Guid> LoadedPackages
    {
        get { lock (_loaded) return [.. _loaded.Keys]; }
    }

    /// <summary>Al arrancar: carga los paquetes con estado Installed y aplica el modelo resultante.</summary>
    public async Task LoadInstalledAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var scope = environment.CreateScope(scopes);
            await using var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken);
            var installed = await context.Set<ExtensionPackage>().AsNoTracking().Where(p => p.Status == PackageStatus.Installed).OrderBy(p => p.InstalledAt).ToListAsync(cancellationToken);
            foreach (var package in installed)
            {
                // La extensión pasó a compilarse con el host (un host propio que la referencia): manda la del host.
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
                    // Se ve en Extensions (03/12/2026): por ejemplo, un paquete instalado antes que hoy no pasa el escaneo de API.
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

    /// <summary>Instala un paquete validado: lo carga, recompila el modelo y crea sus tablas. Si falla, queda en Failed con el motivo.</summary>
    public async Task InstallAsync(Guid packageId, CancellationToken cancellationToken = default)
    {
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
            // Validado antes de que el host la compilara (un host propio que la referencia): el modelo la tendría dos veces.
            if (BuiltInExtensions.Contains(package.ExtensionId))
                throw new InvalidOperationException(T("The extension {0} is compiled into the host; it cannot also be installed as a package.", package.ExtensionId));

            // Otra versión de la misma extensión instalada: se sustituye en el modelo (el esquema conserva los datos).
            var previous = await context.Set<ExtensionPackage>().AsNoTracking()
                .Where(p => p.ExtensionId == package.ExtensionId && p.Status == PackageStatus.Installed && p.SystemId != packageId).ToListAsync(cancellationToken);
            // Se descarga lo que haya en memoria de esa misma extensión, también lo que ya no figure como Installed
            // (por ejemplo, un paquete borrado de la tabla con el host arrancado): si no, la extensión se compilaría dos veces.
            var unloaded = new List<(Guid Id, ExtensionLoadContext Context, Assembly Assembly)>();
            lock (_loaded)
            {
                foreach (var (id, entry) in _loaded.Where(l => l.Key != packageId && ExtensionIdOf(l.Value.Assembly) == package.ExtensionId).ToList())
                {
                    _loaded.Remove(id);
                    unloaded.Add((id, entry.Context, entry.Assembly));
                }
            }

            // Las instaladas como paquete que dependen de ella (también de forma indirecta) se enlazaron con el ensamblado que
            // sale: se vuelven a cargar después de la nueva versión para que usen el suyo.
            var dependents = PackageDependentsOf(package.ExtensionId, packageId);
            lock (_loaded)
            {
                foreach (var (id, _, _) in dependents)
                {
                    if (_loaded.Remove(id, out var entry))
                        unloaded.Add((id, entry.Context, entry.Assembly));
                }
            }

            try
            {
                var assembly = Load(package);
                var messages = new List<string>();
                if (!ExtensionValidator.CheckVersions(assembly, package.Version, [.. BaseAndLoaded(except: packageId), .. unloaded.Select(u => u.Assembly)], messages))
                    throw new ExtensionVersionException(T("{0} {1} cannot be installed: {2}", package.ExtensionId, package.Version,
                        string.Join(" ", messages.Where(m => m.StartsWith("ERR", StringComparison.Ordinal)).Select(m => m[4..]))));
                foreach (var dependent in await PackagesAsync(factory, dependents.Select(d => d.Id), cancellationToken))
                    Load(dependent);
                // Actualizar una producción (03/12/2026, hallazgo 8 del informe de solidez): antes de tocar el esquema y los
                // datos, una copia de la base; sin copia no se actualiza (DF0388).
                if (previous.Count > 0 && environment.Type == DotFoundry.ControlPlane.EnvironmentType.Production && !environment.IsControlPlane
                    && scope.ServiceProvider.GetService<PlatformOptions>() is { BackupBeforeUpgrade: true }
                    && scope.ServiceProvider.GetService<EnvironmentSnapshots>() is { } snapshots)
                    await snapshots.BackupAsync(environment, $"{package.ExtensionId} {string.Join(", ", previous.Select(p => p.Version))} -> {package.Version}", cancellationToken);
                await ApplyAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                // Cualquier fallo (también uno inesperado del código de la extensión) deja el catálogo y el modelo vivo como
                // estaban: ApplyAsync ya volvió al modelo anterior (03/12/2026).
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
                throw;
            }

            var now = time.GetUtcNow();
            foreach (var old in previous)
                await SetStatusAsync(factory, old.SystemId, PackageStatus.Uninstalled, $"OK  Replaced by version {package.Version}.", null, cancellationToken);
            await SetStatusAsync(factory, packageId, PackageStatus.Installed, "OK  Installed.", now, cancellationToken);
            logger.LogInformation("Extension {Extension} {Version} installed.", package.ExtensionId, package.Version);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Quita la extensión del modelo; sus tablas y datos se quedan en la base de datos. Si otra
    /// extensión instalada depende de ella, se rechaza con la lista, salvo con <paramref name="withDependents"/>, que también
    /// desinstala esas (las que dependen de las que dependen, etc.). Una extensión compilada con el host que dependa de ella
    /// impide siempre desinstalarla. Devuelve los ids de las extensiones desinstaladas.
    /// </summary>
    public async Task<IReadOnlyList<string>> UninstallAsync(Guid packageId, bool withDependents = false, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            string? extensionId;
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
            }
            return [.. removed.Select(r => r.ExtensionId)];
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Los paquetes cargados que dependen de <paramref name="extensionId"/> (directa o indirectamente), sin <paramref name="except"/>,
    /// en orden de dependencias: primero los que solo dependen de ella.
    /// </summary>
    private List<(Guid Id, string ExtensionId, Assembly Assembly)> PackageDependentsOf(string extensionId, Guid except)
    {
        List<(Guid Id, Assembly Assembly)> loaded;
        lock (_loaded)
            loaded = [.. _loaded.Where(l => l.Key != except).Select(l => (l.Key, l.Value.Assembly))];
        var ordered = ExtensionGraph.DependentsOf(extensionId, loaded.Select(l => l.Assembly));
        return [.. ordered.Select(a => loaded.First(l => l.Assembly == a)).Select(l => (l.Id, ExtensionIdOf(l.Assembly)!, l.Assembly))];
    }

    /// <summary>Lo que forma el modelo sin el paquete <paramref name="except"/>.</summary>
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
    /// Al arrancar: un paquete cuya dependencia no está o es más vieja de lo que pide no se carga (y así los que dependen de
    /// él, en cadena); queda <see cref="PackageStatus.Failed"/> con el motivo y el entorno arranca con el resto en lugar de
    /// detenerse por <c>DF0291</c>.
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

    /// <summary>Añade una línea al informe del paquete instalado de esa extensión (si es un paquete), sin cambiar su estado.</summary>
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

    private static string? ExtensionIdOf(Assembly assembly) => assembly.GetCustomAttribute<DotFoundry.Extensions.ExtensionAttribute>()?.Id;

    private Assembly Load(ExtensionPackage package)
    {
        var contents = ExtensionPackageReader.Read(package.Content);
        var context = new ExtensionLoadContext($"{package.ExtensionId}:{package.Version}:{package.SystemId:N}", package.ExtensionId, contents.Assemblies, () => Assemblies);
        var assembly = context.LoadExtension();
        lock (_loaded)
            _loaded[package.SystemId] = (context, assembly);
        return assembly;
    }

    /// <summary>
    /// Compila el modelo con lo cargado, lo publica (con los servicios de las extensiones) y sincroniza el esquema; si el
    /// esquema falla, vuelve al modelo anterior. Después corren los pasos de instalación o actualización de lo nuevo, se
    /// registran sus jobs y se sincronizan sus conjuntos de permisos (<see cref="Extensibility.ExtensionLifecycleRunner"/>).
    /// </summary>
    private async Task ApplyAsync(CancellationToken cancellationToken)
    {
        var previous = Models.Current;
        var model = MetadataCompiler.Compile(Assemblies);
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
                // Un paso de instalación que falla no deja publicada una versión que oficialmente no está instalada
                // (03/12/2026): las sesiones vuelven al modelo anterior. El esquema añadido se queda (solo son añadidos).
                await environment.ReplaceModelAsync(previous);
                throw;
            }
        }
    }

    // Al arrancar, el entorno hace la reconciliación una sola vez al final (después de cargar los paquetes instalados).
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
            // La actualización anotada era de la versión instalada: al dejar de estarlo (o al instalarse otra vez) se comprueba de nuevo.
            row.AvailableVersion = null;
            row.AvailableFrom = null;
        }, cancellationToken);
    }
}

/// <summary>Un paquete que no cumple las reglas de versión al instalarse (dependencia vieja, bajada de versión…).</summary>
public sealed class ExtensionVersionException(string message) : InvalidOperationException(message);
