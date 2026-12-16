using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using static DotFoundry.Globalization.Translations;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Runtime.Extensions;

namespace DotFoundry.Runtime.Environments;

/// <summary>
/// The environments loaded in this process. The control plane (customers and environments) lives in the database of the
/// configured connection string; each customer environment is another database on the same server, registered in
/// <c>dotfoundry_control.environment</c>, which the environment reaches with its own PostgreSQL role
/// (<see cref="EnvironmentDatabaseRoles"/>). Active ones are loaded at startup; the provisioner adds or removes the ones it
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
    private readonly IDataProtector? _passwords;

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
                _passwords = protection.CreateProtector("DotFoundry.EnvironmentRoles.v1");
            }
        Roles = new EnvironmentDatabaseRoles(controlConnectionString);
        _environmentAssemblies = [typeof(ExtensionCatalog).Assembly, .. options.SystemExtensions, .. options.Extensions];
        ControlPlane = new EnvironmentRuntime(options.ControlEnvironmentName, EnvironmentType.Production, string.Empty, controlConnectionString, isControlPlane: true,
            [typeof(ExtensionCatalog).Assembly, typeof(ControlPlaneExtension).Assembly, .. options.SystemExtensions], scopes, loggers);
    }

    /// <summary>Control plane connection string; also the administrator connection used to create and drop databases.</summary>
    public string ControlConnectionString { get; }

    internal EnvironmentDatabaseRoles Roles { get; }

    /// <summary>
    /// The platform connects to PostgreSQL as a superuser (<c>DF0125</c>): a superuser ignores the environment roles, so
    /// whoever obtains that connection reaches every database. Checked at startup.
    /// </summary>
    public bool ConnectsAsSuperuser { get; private set; }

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

    /// <summary>
    /// At startup: prepares the control plane and loads the active environments this process serves (one that fails is
    /// recorded and skipped). The others are remembered as <see cref="Remote"/>: on the main instance, those that run in a
    /// container; on an environment's container, every environment but its own.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await ControlPlane.InitializeAsync(_scopes, cancellationToken);
        ConnectsAsSuperuser = await Roles.IsSuperuserAsync(cancellationToken);
        if (ConnectsAsSuperuser)
            _logger.LogWarning("The platform connects to PostgreSQL as a superuser, which bypasses the per-environment database roles, and could not move to its own application role: {Reason} ({Code})",
                _options.ApplicationRoleFailure ?? "not attempted", ExtensionSecurityErrors.SuperuserConnection);
        try
        {
            await Roles.RevokePublicConnectAsync(new NpgsqlConnectionStringBuilder(ControlConnectionString).Database!, cancellationToken);
        }
        catch (PostgresException ex)
        {
            _logger.LogWarning(ex, "CONNECT on the control plane database could not be revoked from PUBLIC: environment roles may connect to it. ({Code})", ExtensionSecurityErrors.EnvironmentRoleFailed);
        }
        var active = await ActiveRowsAsync(cancellationToken);
        if (WorkerEnvironment is { } own && !active.Any(e => string.Equals(e.Name, own, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Environment '{own}' does not exist or is not active, so this container has nothing to serve. ({Hosting.HostingErrors.WorkerConfiguration})");
        foreach (var environment in active)
        {
            if (!ServedHere(environment))
            {
                _remote[environment.Name] = RemoteEnvironment.From(environment);
                continue;
            }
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
                if (WorkerEnvironment is not null) throw;
            }
        }
        _logger.LogInformation("{Count} environment(s) loaded: {Names}. {Remote} served elsewhere.", _environments.Count, string.Join(", ", _environments.Keys.Order()), _remote.Count);
    }

    /// <summary>
    /// Reads again which active environments are served by another process (an environment moved to a container, created or
    /// deleted elsewhere). The main instance calls it after each change; an environment's container, every minute.
    /// </summary>
    public async Task RefreshRemoteAsync(CancellationToken cancellationToken = default)
    {
        var active = await ActiveRowsAsync(cancellationToken);
        var remote = active.Where(e => !ServedHere(e) && !_environments.ContainsKey(e.Name)).ToDictionary(e => e.Name, RemoteEnvironment.From, StringComparer.OrdinalIgnoreCase);
        foreach (var name in _remote.Keys.Where(n => !remote.ContainsKey(n)))
            _remote.TryRemove(name, out _);
        foreach (var (name, environment) in remote)
            _remote[name] = environment;
    }

    private async Task<List<TenantEnvironment>> ActiveRowsAsync(CancellationToken cancellationToken)
    {
        await using var scope = ControlPlane.CreateScope(_scopes);
        await using var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken);
        _tiers = await context.Set<EnvironmentTier>().AsNoTracking().ToDictionaryAsync(t => t.Code, StringComparer.OrdinalIgnoreCase, cancellationToken);
        return await context.Set<TenantEnvironment>().AsNoTracking().Where(e => e.State == EnvironmentState.Active).OrderBy(e => e.Name).ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Whether this process loads the environment: an environment's container only its own; the main instance those that do
    /// not run in a container.
    /// </summary>
    public bool ServedHere(TenantEnvironment environment)
        => WorkerEnvironment is { } own
            ? string.Equals(environment.Name, own, StringComparison.OrdinalIgnoreCase)
            : environment.Hosting == EnvironmentHosting.InProcess;

    /// <summary>The environment this process is the container of, or null on the main instance.</summary>
    public string? WorkerEnvironment => string.IsNullOrWhiteSpace(_options.WorkerEnvironment) ? null : _options.WorkerEnvironment;

    private readonly ConcurrentDictionary<string, RemoteEnvironment> _remote = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, EnvironmentTier> _tiers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The active environments another process serves, ordered by name.</summary>
    public IReadOnlyList<RemoteEnvironment> Remote => [.. _remote.Values.OrderBy(e => e.Name, StringComparer.Ordinal)];

    /// <summary>An active environment served by another process, or null.</summary>
    public RemoteEnvironment? FindRemote(string? name) => string.IsNullOrEmpty(name) ? null : _remote.GetValueOrDefault(name);

    /// <summary>Records that an environment is served by another process (it was moved to a container) and unloads it here.</summary>
    public void SetRemote(TenantEnvironment environment)
    {
        Remove(environment.Name);
        _remote[environment.Name] = RemoteEnvironment.From(environment);
    }

    /// <summary>An environment by name wherever it is served (including the control plane), or null.</summary>
    public IEnvironmentDescriptor? Describe(string? name) => (IEnvironmentDescriptor?)Find(name) ?? FindRemote(name);

    /// <summary>Every active customer environment, loaded here or not, ordered by name: the environment menus list these.</summary>
    public IReadOnlyList<IEnvironmentDescriptor> All
        => [.. _environments.Values.Cast<IEnvironmentDescriptor>().Concat(_remote.Values).OrderBy(e => e.Name, StringComparer.Ordinal)];

    private readonly ConcurrentDictionary<string, string> _failures = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Why an active environment was not loaded at startup (or when registered), or null if it is loaded or was not
    /// attempted. Shown by the admin center.
    /// </summary>
    public string? FailureOf(string name) => _failures.GetValueOrDefault(name);

    /// <summary>The active environments that could not be loaded, with the reason (for health and the admin center).</summary>
    public IReadOnlyDictionary<string, string> FailedEnvironments => _failures;

    private readonly ConcurrentDictionary<string, string> _roleFailures = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What weakens an environment's isolation without stopping it, for the admin center: its own database role could not
    /// be applied (<c>DF0129</c>) or the platform connects as a superuser (<c>DF0125</c>).
    /// </summary>
    public IReadOnlyList<string> IsolationWarningsOf(string name)
    {
        var warnings = new List<string>();
        if (_roleFailures.TryGetValue(name, out var failure))
            warnings.Add(T("The environment uses the platform's database connection because its own database role could not be applied: {0} ({1})", failure, ExtensionSecurityErrors.EnvironmentRoleFailed));
        if (ConnectsAsSuperuser)
            warnings.Add(T("The platform connects to PostgreSQL as a superuser, which bypasses the environment database roles. ({0})", ExtensionSecurityErrors.SuperuserConnection));
        return warnings;
    }

    /// <summary>Loads an environment (synchronizes its schema and installed packages) and makes it available to sessions.</summary>
    public async Task<EnvironmentRuntime> RegisterAsync(TenantEnvironment environment, CancellationToken cancellationToken = default)
    {
        var connectionString = _environments.ContainsKey(environment.Name) ? null : await ConnectionStringForAsync(environment, cancellationToken);
        var runtime = _environments.GetOrAdd(environment.Name, name => new EnvironmentRuntime(name, environment.Type, environment.CustomerCode,
            connectionString ?? ConnectionStringFor(environment.DatabaseName, maxPoolSize: TierPoolSize(environment.TierCode)), isControlPlane: false, _environmentAssemblies, _scopes, _loggers));
        _remote.TryRemove(environment.Name, out _);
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
        _remote.TryRemove(name, out _);
        if (_environments.TryRemove(name, out var runtime))
            NpgsqlConnection.ClearPool(new NpgsqlConnection(runtime.ConnectionString));
    }

    /// <summary>
    /// The connection the database file store uses for <paramref name="databaseName"/>: the loaded environment's own (its
    /// role), or the platform's for a database no environment has loaded (one being copied or restored).
    /// </summary>
    public string StorageConnectionStringFor(string databaseName)
        => _environments.Values.FirstOrDefault(e => string.Equals(e.DatabaseName, databaseName, StringComparison.Ordinal))?.ConnectionString
            ?? ConnectionStringFor(databaseName);

    /// <summary>
    /// An environment's connection: the control plane's pointing to another database on the same server. Each environment has
    /// its own connection pool; without a size in the connection string, at most
    /// <see cref="PlatformOptions.EnvironmentMaxPoolSize"/> (with Npgsql's default of 100, two busy environments already
    /// exhausted PostgreSQL's 100 connections).
    /// </summary>
    public string ConnectionStringFor(string databaseName, string? role = null, string? password = null, int? maxPoolSize = null)
    {
        var builder = new NpgsqlConnectionStringBuilder(ControlConnectionString) { Database = databaseName };
        if (role is not null)
        {
            builder.Username = role;
            builder.Password = password;
        }
        if (maxPoolSize is > 0)
            builder.MaxPoolSize = maxPoolSize.Value;
        else if (!new NpgsqlConnectionStringBuilder(ControlConnectionString).ContainsKey("Maximum Pool Size"))
            builder.MaxPoolSize = _options.EnvironmentMaxPoolSize;
        return builder.ConnectionString;
    }

    /// <summary>
    /// The environment's connection with its own role: applies the role (creating it, or migrating a database from before
    /// roles) and keeps its password, protected, in the control plane. A password that is missing or can no longer be read
    /// (lost Data Protection keys) is replaced. If the role cannot be applied, the environment still loads with the
    /// platform's connection and the reason is shown in the admin center (<c>DF0129</c>); the next load tries again.
    /// </summary>
    private async Task<string> ConnectionStringForAsync(TenantEnvironment environment, CancellationToken cancellationToken)
    {
        try
        {
            var password = Unprotect(environment.DatabasePassword);
            var stored = password is not null;
            password ??= EnvironmentDatabaseRoles.NewPassword();
            await Roles.EnsureAsync(environment.DatabaseName, password, cancellationToken);
            if (!stored && _passwords is not null)
                await SavePasswordAsync(environment.Name, _passwords.Protect(password), cancellationToken);
            _roleFailures.TryRemove(environment.Name, out _);
            return ConnectionStringFor(environment.DatabaseName, environment.DatabaseName, password, TierPoolSize(environment.TierCode));
        }
        catch (PostgresException ex)
        {
            _roleFailures[environment.Name] = ex.MessageText;
            _logger.LogError(ex, "Environment {Environment} could not get its own database role and uses the platform connection. ({Code})", environment.Name, ExtensionSecurityErrors.EnvironmentRoleFailed);
            return ConnectionStringFor(environment.DatabaseName, maxPoolSize: TierPoolSize(environment.TierCode));
        }
    }

    private string? Unprotect(string? stored)
    {
        if (_passwords is null || string.IsNullOrEmpty(stored)) return null;
        try
        {
            return _passwords.Unprotect(stored);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private async Task SavePasswordAsync(string name, string protectedPassword, CancellationToken cancellationToken)
    {
        await using var scope = ControlPlane.CreateScope(_scopes);
        await using var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken);
        await context.Set<TenantEnvironment>().Where(e => e.Name == name)
            .ExecuteUpdateAsync(set => set.SetProperty(e => e.DatabasePassword, protectedPassword), cancellationToken);
    }

    /// <summary>The connections of the environment's tier, if it has one with a limit.</summary>
    private int? TierPoolSize(string? tierCode)
        => tierCode is not null && _tiers.GetValueOrDefault(tierCode) is { MaxConnections: > 0 } tier ? tier.MaxConnections : null;
}
