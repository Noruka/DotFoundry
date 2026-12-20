using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Runtime.Security;
using DotFoundry.Security;
using Xunit;

namespace DotFoundry.Testing;

/// <summary>
/// A DotFoundry environment for tests, like the host's but without web or Hangfire: its own PostgreSQL database (control
/// plane and <c>production</c> environment, prefixed with the database name), the extensions from
/// <see cref="Configure"/> installed the same way as on the platform (schema, per-environment and per-company Install,
/// permission sets, <c>IExtensionStartup</c> services), and everything dropped at the end.
/// </summary>
/// <remarks>
/// With xUnit v3 it is used as a class or collection fixture (<c>IClassFixture&lt;MyEnvironment&gt;</c>, where
/// <c>MyEnvironment</c> derives from this class and overrides <see cref="Configure"/>). Without a database (DF0300),
/// <see cref="Session"/> and <see cref="Admin"/> skip the test with <c>Assert.Skip</c> instead of failing.
/// </remarks>
public class DotFoundryTestEnvironment : IAsyncLifetime
{
    private readonly DotFoundryTestOptions _options = new();
    // 22 hex digits: with "_default_production" the name fits PostgreSQL's 63-character limit.
    private readonly string _database = $"dotfoundry_test_{Guid.NewGuid():N}"[..38];
    private ServiceProvider? _provider;
    private EnvironmentRuntime? _runtime;
    private string? _admin;

    /// <summary>
    /// The jobs the code enqueued or scheduled with <c>IJobScheduler</c> (they do not run on their own: see
    /// <see cref="TestSession.RunJobAsync{TJob}"/>).
    /// </summary>
    public TestJobScheduler Jobs { get; } = new();

    /// <summary>The telemetry events the code and the platform sent (<c>ITelemetry&lt;T&gt;</c> and the <c>DFT</c> signals).</summary>
    public TestTelemetry Telemetry { get; } = new();

    /// <summary>A database is available for the tests.</summary>
    public bool IsAvailable => _provider is not null;

    /// <summary>The test database name; the environment databases carry this prefix and are dropped with it.</summary>
    public string DatabaseName => _database;

    /// <summary>The environment's first company: the one used by sessions that do not ask for another.</summary>
    public string DefaultCompany => _options.Companies.FirstOrDefault() ?? Defaults.DefaultCompanyName;

    private static readonly PlatformOptions Defaults = new();

    /// <summary>The environment's clock (the one from <see cref="DotFoundryTestOptions.UseClock"/>).</summary>
    public TimeProvider Clock => _options.Clock;

    /// <summary>
    /// Which extensions to install and with which companies, clock and replaced services. Each test environment
    /// overrides it.
    /// </summary>
    protected virtual void Configure(DotFoundryTestOptions options) { }

    /// <summary>The environment once set up; throws DF0300 if there is no database.</summary>
    public EnvironmentRuntime Runtime => _runtime ?? throw Unavailable();

    /// <summary>The environment's current metadata model (the installed extensions and the platform).</summary>
    public MetadataModel Model => Runtime.Models.Current;

    public IServiceProvider Services => _provider ?? throw Unavailable();

    public async ValueTask InitializeAsync()
    {
        Configure(_options);
        CheckDependencies(_options.Extensions);
        // The model is checked before touching the database: an extension that does not compile fails even without
        // PostgreSQL.
        if (_options.Extensions.Count > 0)
            DotFoundryAssert.CompilesWithoutErrors(_options.Extensions[^1], [.. _options.Extensions.SkipLast(1)]);
        _admin = _options.ConnectionString;
        if (string.IsNullOrWhiteSpace(_admin))
            return;

        await using (var connection = new NpgsqlConnection(_admin))
        {
            await connection.OpenAsync();
            await using var create = new NpgsqlCommand($"create database \"{_database}\"", connection);
            await create.ExecuteNonQueryAsync();
        }
        var control = new NpgsqlConnectionStringBuilder(_admin) { Database = _database }.ConnectionString;
        _provider = BuildServices(control);
        try
        {
            var registry = _provider.GetRequiredService<EnvironmentRegistry>();
            await registry.StartAsync();
            await _provider.GetRequiredService<EnvironmentProvisioner>().EnsureDefaultEnvironmentAsync();
            _runtime = registry.Environments.Single(e => e.Name == Defaults.DefaultEnvironmentName);
        }
        catch (MetadataException ex)
        {
            throw new DotFoundryTestException(DotFoundryTestErrors.ExtensionInvalid,
                $"The extensions do not compile as a model:{Environment.NewLine}{string.Join(Environment.NewLine, ex.Errors)}");
        }
        foreach (var company in _options.Companies.Where(c => !c.Equals(Defaults.DefaultCompanyName, StringComparison.OrdinalIgnoreCase)))
        {
            await using var scope = Scope(company: null, TestIdentity.Platform);
            await scope.ServiceProvider.GetRequiredService<CompanyService>().CreateAsync(company, company);
        }
    }

    public async ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        if (_provider is not null)
            await _provider.DisposeAsync();
        if (string.IsNullOrWhiteSpace(_admin))
            return;
        NpgsqlConnection.ClearAllPools();
        await using var connection = new NpgsqlConnection(_admin);
        await connection.OpenAsync();
        var databases = new List<string>();
        await using (var list = new NpgsqlCommand("select datname from pg_database where datname like @prefix", connection))
        {
            list.Parameters.AddWithValue("prefix", _database + "%");
            await using var reader = await list.ExecuteReaderAsync();
            while (await reader.ReadAsync()) databases.Add(reader.GetString(0));
        }
        foreach (var database in databases)
        {
            await using var drop = new NpgsqlCommand($"drop database \"{database}\" with (force)", connection);
            await drop.ExecuteNonQueryAsync();
        }
        // Each environment database had a role of the same name (EnvironmentDatabaseRoles).
        var roles = new List<string>();
        await using (var list = new NpgsqlCommand("select rolname from pg_roles where rolname like @prefix", connection))
        {
            list.Parameters.AddWithValue("prefix", _database + "%");
            await using var reader = await list.ExecuteReaderAsync();
            while (await reader.ReadAsync()) roles.Add(reader.GetString(0));
        }
        foreach (var role in roles)
        {
            await using var dropRole = new NpgsqlCommand($"drop role if exists \"{role}\"", connection);
            await dropRole.ExecuteNonQueryAsync();
        }
    }

    /// <summary>
    /// A session as a user: code (<c>%me</c>, <c>[UserCode]</c> fields), company (the first one by default) and
    /// permission sets declared by the extensions (<c>[PermissionSet]</c>). Without sets, with all permissions.
    /// </summary>
    public TestSession Session(string user = "TEST", string? company = null, params string[] permissionSets)
    {
        var runtime = RequireRuntime();
        var identity = TestIdentity.For(user, permissionSets.Length == 0 ? null : Permissions(runtime, permissionSets));
        return new TestSession(this, Scope(company ?? DefaultCompany, identity), identity, company ?? DefaultCompany);
    }

    /// <summary>A session with all permissions in the default company, to prepare data.</summary>
    public TestSession Admin => Session("ADMIN");

    /// <summary>Without a database, skips the test (xUnit v3) with reason DF0300.</summary>
    public void SkipIfUnavailable() => Assert.SkipUnless(IsAvailable, Unavailable().Message);

    /// <summary>
    /// Resets the environment to freshly installed: empties the tables of the extensions under test (not the platform's),
    /// forgets their installation and runs Install and the upgrades again. Useful between tests of a shared fixture.
    /// </summary>
    public async Task ResetAsync(CancellationToken cancellationToken = default)
    {
        var runtime = RequireRuntime();
        var ids = runtime.Models.Current.Extensions.Where(e => _options.Extensions.Contains(e.Assembly)).Select(e => e.Id).ToList();
        var tables = runtime.Models.Current.Tables.Where(t => t.IsStored && ids.Contains(t.Extension.Id)).ToList();
        if (tables.Count > 0)
        {
            await using var connection = new NpgsqlConnection(runtime.ConnectionString);
            await connection.OpenAsync(cancellationToken);
            var list = string.Join(", ", tables.Select(t => $"\"{t.Schema}\".\"{t.Name}\""));
            await using var truncate = new NpgsqlCommand($"truncate {list} cascade", connection);
            await truncate.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var scope = Scope(company: null, TestIdentity.Platform))
        {
            await using var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken);
            await context.Set<InstalledExtension>().Where(i => ids.Contains(i.ExtensionId)).ExecuteDeleteAsync(cancellationToken);
            await context.Set<UpgradeTag>().Where(t => ids.Contains(t.ExtensionId)).ExecuteDeleteAsync(cancellationToken);
        }
        Jobs.Clear();
        await _provider!.GetRequiredService<ExtensionLifecycleRunner>().ReconcileAsync(runtime, cancellationToken);
    }

    internal EnvironmentRuntime RequireRuntime()
    {
        if (_runtime is null)
        {
            SkipIfUnavailable();
            throw Unavailable();
        }
        return _runtime;
    }

    internal AsyncServiceScope Scope(string? company, TestIdentity identity)
    {
        var scope = _provider!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EnvironmentAccessor>().Use(_runtime!, company);
        scope.ServiceProvider.GetRequiredService<TestIdentityHolder>().Identity = identity;
        return scope;
    }

    private DotFoundryTestException Unavailable() => new(DotFoundryTestErrors.DatabaseUnavailable,
        $"No PostgreSQL for the tests: set {DotFoundryTestOptions.ConnectionStringVariable} (an admin connection that can create databases) or UseConnectionString.");

    /// <summary>
    /// The declared dependencies (<c>[Extension(Dependencies = …)]</c>) must be among the environment's extensions.
    /// </summary>
    private static void CheckDependencies(IReadOnlyList<Assembly> extensions)
    {
        var ids = extensions.Select(a => a.GetCustomAttribute<ExtensionAttribute>()?.Id).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var assembly in extensions)
        {
            var declared = assembly.GetCustomAttribute<ExtensionAttribute>();
            // "id" or "id>=version": only presence matters here; the compiler checks the minimum version (DF0301).
            foreach (var dependency in declared?.Dependencies ?? [])
                if (ExtensionDependency.TryParse(dependency, out var parsed, out _) && !ids.Contains(parsed.Id))
                    throw new DotFoundryTestException(DotFoundryTestErrors.DependencyMissing,
                        $"Extension '{declared!.Id}' depends on '{dependency}': add it with options.AddExtension(…) before or after the extension under test.");
        }
    }

    /// <summary>The effective permissions of some sets declared in code (SUPER grants all of them).</summary>
    private static IPermissions Permissions(EnvironmentRuntime runtime, IReadOnlyList<string> codes)
    {
        if (codes.Contains("SUPER", StringComparer.OrdinalIgnoreCase))
            return AllowAllPermissions.Instance;
        var model = runtime.Models.Current;
        var entries = new List<DotFoundry.Security.Model.PermissionSetEntry>();
        foreach (var code in codes)
        {
            var set = model.PermissionSets.FirstOrDefault(p => p.Code.Equals(code, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"No extension declares the permission set '{code}'. Declared: {string.Join(", ", model.PermissionSets.Select(p => p.Code))}.", nameof(codes));
            entries.AddRange(DotFoundry.Security.Services.PermissionSetSync.Entries(set));
        }
        return DotFoundry.Security.Services.PrincipalPermissions.For(DotFoundry.Security.Services.EffectivePermissions.From(entries), runtime.Models);
    }

    /// <summary>
    /// The platform services as the host registers them, without Hangfire or web, with the test session's identity.
    /// </summary>
    private ServiceProvider BuildServices(string control)
    {
        var services = new ServiceCollection();
        var options = new PlatformOptions { EnvironmentDatabasePrefix = _database + "_", RunJobServer = false, BackupBeforeUpgrade = false };
        options.Extensions.AddRange(_options.Extensions);
        if (_options.ExtensionServices.Count > 0)
            options.ExtensionServiceOverrides = collection => { foreach (var configure in _options.ExtensionServices) configure(collection); };
        services.AddSingleton(Telemetry);
        services.AddDotFoundryTestPlatform(options, control, _options.Clock, Path.Combine(Path.GetTempPath(), "dotfoundry-tests", _database), Jobs);
        foreach (var configure in _options.PlatformServices)
            configure(services);
        return services.BuildServiceProvider();
    }
}
