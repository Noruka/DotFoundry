using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Runtime.Extensions;

namespace DotFoundry.Runtime.Environments;

/// <summary>
/// The environments loaded in this process. The control plane (customers and environments) lives in the database of the
/// configured connection string; each customer environment is another database on the same server, registered in
/// <c>dotfoundry_control.environment</c>. Active ones are loaded at startup; the provisioner adds or removes the ones it
/// creates or deletes.
/// </summary>
public sealed class EnvironmentRegistry : IDisposable
{
    private IDisposable? _secrets;

    /// <summary>Unhooks the <c>[Secret]</c> field encryption (the container disposes this when the host shuts down).</summary>
    public void Dispose() => _secrets?.Dispose();

    private readonly PlatformOptions _options;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger<EnvironmentRegistry> _logger;
    private readonly ConcurrentDictionary<string, EnvironmentRuntime> _environments = new(StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyList<Assembly> _environmentAssemblies;

    public EnvironmentRegistry(PlatformOptions options, string controlConnectionString, IServiceScopeFactory scopes, ILoggerFactory loggers)
    {
        _options = options;
        _scopes = scopes;
        _loggers = loggers;
        _logger = loggers.CreateLogger<EnvironmentRegistry>();
        ControlConnectionString = controlConnectionString;
        // [Secret] fields are encrypted with the instance's Data Protection keys.
        using (var scope = scopes.CreateScope())
            if (scope.ServiceProvider.GetService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>() is { } protection)
            {
                var protector = protection.CreateProtector("DotFoundry.Secrets.v1");
                _secrets = DotFoundry.Data.SecretValues.Use(text => Microsoft.AspNetCore.DataProtection.DataProtectionCommonExtensions.Protect(protector, text), text => Microsoft.AspNetCore.DataProtection.DataProtectionCommonExtensions.Unprotect(protector, text));
            }
        _environmentAssemblies = [typeof(ExtensionCatalog).Assembly, .. options.SystemExtensions, .. options.Extensions];
        ControlPlane = new EnvironmentRuntime(options.ControlEnvironmentName, EnvironmentType.Production, string.Empty, controlConnectionString, isControlPlane: true,
            [typeof(ExtensionCatalog).Assembly, typeof(ControlPlaneExtension).Assembly, .. options.SystemExtensions], scopes, loggers);
    }

    /// <summary>Control plane connection string; also the administrator connection used to create and drop databases.</summary>
    public string ControlConnectionString { get; }

    /// <summary>The control plane as an environment: customers, environments and Hangfire.</summary>
    public EnvironmentRuntime ControlPlane { get; }

    /// <summary>The loaded customer environments, ordered by name.</summary>
    public IReadOnlyList<EnvironmentRuntime> Environments => _environments.Values.OrderBy(e => e.Name, StringComparer.Ordinal).ToList();

    /// <summary>
    /// The environment a session enters when it has not chosen one: the one named
    /// <see cref="PlatformOptions.DefaultEnvironmentName"/> if it exists; otherwise the first production environment; if there
    /// is none, the control plane.
    /// </summary>
    public EnvironmentRuntime Default =>
        Find(_options.DefaultEnvironmentName)
        ?? Environments.FirstOrDefault(e => e.Type == EnvironmentType.Production)
        ?? Environments.FirstOrDefault()
        ?? ControlPlane;

    /// <summary>A loaded environment by name (including the control plane), or null.</summary>
    public EnvironmentRuntime? Find(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (string.Equals(name, ControlPlane.Name, StringComparison.OrdinalIgnoreCase)) return ControlPlane;
        return _environments.GetValueOrDefault(name);
    }

    /// <summary>At startup: prepares the control plane and loads the active environments (one that fails is recorded and skipped).</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await ControlPlane.InitializeAsync(_scopes, cancellationToken);
        List<TenantEnvironment> active;
        await using (var scope = ControlPlane.CreateScope(_scopes))
        await using (var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken))
        {
            active = await context.Set<TenantEnvironment>().AsNoTracking().Where(e => e.State == EnvironmentState.Active).OrderBy(e => e.Name).ToListAsync(cancellationToken);
        }
        foreach (var environment in active)
        {
            try
            {
                await RegisterAsync(environment, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // Any failure of an environment (database, schema, metadata or extension code) excludes only that environment: the rest
                // start and the admin center shows the reason.
                _failures[environment.Name] = ex.GetBaseException().Message;
                _logger.LogError(ex, "Environment {Environment} could not be loaded and is skipped.", environment.Name);
            }
        }
        _logger.LogInformation("{Count} environment(s) loaded: {Names}.", _environments.Count, string.Join(", ", _environments.Keys.Order()));
    }

    private readonly ConcurrentDictionary<string, string> _failures = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Why an active environment was not loaded at startup (or when registered), or null if it is loaded or was not
    /// attempted. Shown by the admin center.
    /// </summary>
    public string? FailureOf(string name) => _failures.GetValueOrDefault(name);

    /// <summary>The active environments that could not be loaded, with the reason (for health and the admin center).</summary>
    public IReadOnlyDictionary<string, string> FailedEnvironments => _failures;

    /// <summary>Loads an environment (synchronizes its schema and installed packages) and makes it available to sessions.</summary>
    public async Task<EnvironmentRuntime> RegisterAsync(TenantEnvironment environment, CancellationToken cancellationToken = default)
    {
        var runtime = _environments.GetOrAdd(environment.Name, name => new EnvironmentRuntime(name, environment.Type, environment.CustomerCode,
            ConnectionStringFor(environment.DatabaseName), isControlPlane: false, _environmentAssemblies, _scopes, _loggers));
        runtime.TimeZone = environment.TimeZone;
        try
        {
            await runtime.InitializeAsync(_scopes, cancellationToken);
        }
        catch
        {
            _environments.TryRemove(environment.Name, out _);
            throw;
        }
        _failures.TryRemove(environment.Name, out _);
        return runtime;
    }

    /// <summary>Removes an environment from sessions (before dropping its database) and closes its pooled connections.</summary>
    public void Remove(string name)
    {
        if (_environments.TryRemove(name, out var runtime))
            NpgsqlConnection.ClearPool(new NpgsqlConnection(runtime.ConnectionString));
    }

    /// <summary>
    /// An environment's connection: the control plane's pointing to another database on the same server. Each environment has
    /// its own connection pool; without a size in the connection string, at most
    /// <see cref="PlatformOptions.EnvironmentMaxPoolSize"/> (with Npgsql's default of 100, two busy environments already
    /// exhausted PostgreSQL's 100 connections).
    /// </summary>
    public string ConnectionStringFor(string databaseName)
    {
        var builder = new NpgsqlConnectionStringBuilder(ControlConnectionString) { Database = databaseName };
        if (!new NpgsqlConnectionStringBuilder(ControlConnectionString).ContainsKey("Maximum Pool Size"))
            builder.MaxPoolSize = _options.EnvironmentMaxPoolSize;
        return builder.ConnectionString;
    }
}
