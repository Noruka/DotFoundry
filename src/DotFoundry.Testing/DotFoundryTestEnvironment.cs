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
/// Un entorno de DotFoundry para pruebas, como el del host pero sin web ni Hangfire: una base de datos PostgreSQL propia
/// (plano de control y entorno <c>production</c>, con el nombre de la base como prefijo), las extensiones de
/// <see cref="Configure"/> instaladas por el mismo camino que en la plataforma (esquema, Install por entorno y por empresa,
/// conjuntos de permisos, servicios de <c>IExtensionStartup</c>) y todo borrado al terminar.
/// </summary>
/// <remarks>
/// Con xUnit v3 se usa como fixture de clase o de colección (<c>IClassFixture&lt;MiEntorno&gt;</c>, donde <c>MiEntorno</c>
/// deriva de esta clase y sobrescribe <see cref="Configure"/>). Sin base de datos (DF0300), <see cref="Session"/> y
/// <see cref="Admin"/> saltan la prueba con <c>Assert.Skip</c> en vez de fallar.
/// </remarks>
public class DotFoundryTestEnvironment : IAsyncLifetime
{
    private readonly DotFoundryTestOptions _options = new();
    private readonly string _database = $"dotfoundry_test_{Guid.NewGuid():N}"[..38]; // 22 cifras: con «_default_production» cabe en los 63 caracteres de PostgreSQL
    private ServiceProvider? _provider;
    private EnvironmentRuntime? _runtime;
    private string? _admin;

    /// <summary>Los jobs que el código encoló o programó con <c>IJobScheduler</c> (no se ejecutan solos: ver <see cref="TestSession.RunJobAsync{TJob}"/>).</summary>
    public TestJobScheduler Jobs { get; } = new();

    /// <summary>Hay base de datos para las pruebas.</summary>
    public bool IsAvailable => _provider is not null;

    /// <summary>El nombre de la base de datos de la prueba; las del entorno llevan este prefijo y se borran con ella.</summary>
    public string DatabaseName => _database;

    /// <summary>La primera empresa del entorno: la de las sesiones que no piden otra.</summary>
    public string DefaultCompany => _options.Companies.FirstOrDefault() ?? Defaults.DefaultCompanyName;

    private static readonly PlatformOptions Defaults = new();

    /// <summary>El reloj del entorno (el de <see cref="DotFoundryTestOptions.UseClock"/>).</summary>
    public TimeProvider Clock => _options.Clock;

    /// <summary>Qué extensiones instalar y con qué empresas, reloj y servicios sustituidos. Lo sobrescribe cada entorno de prueba.</summary>
    protected virtual void Configure(DotFoundryTestOptions options) { }

    /// <summary>El entorno ya montado; lanza DF0300 si no hay base de datos.</summary>
    public EnvironmentRuntime Runtime => _runtime ?? throw Unavailable();

    /// <summary>El modelo de metadatos vigente del entorno (las extensiones instaladas y la plataforma).</summary>
    public MetadataModel Model => Runtime.Models.Current;

    public IServiceProvider Services => _provider ?? throw Unavailable();

    public async ValueTask InitializeAsync()
    {
        Configure(_options);
        CheckDependencies(_options.Extensions);
        // El modelo se comprueba antes de tocar la base: una extensión que no compila falla aunque no haya PostgreSQL.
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
    }

    /// <summary>
    /// Una sesión como un usuario: código (<c>%me</c>, campos <c>[UserCode]</c>), empresa (por defecto la primera) y
    /// conjuntos de permisos declarados por las extensiones (<c>[PermissionSet]</c>). Sin conjuntos, con todos los permisos.
    /// </summary>
    public TestSession Session(string user = "TEST", string? company = null, params string[] permissionSets)
    {
        var runtime = RequireRuntime();
        var identity = TestIdentity.For(user, permissionSets.Length == 0 ? null : Permissions(runtime, permissionSets));
        return new TestSession(this, Scope(company ?? DefaultCompany, identity), identity, company ?? DefaultCompany);
    }

    /// <summary>Una sesión con todos los permisos en la empresa por defecto, para preparar datos.</summary>
    public TestSession Admin => Session("ADMIN");

    /// <summary>Si no hay base de datos, salta la prueba (xUnit v3) con el motivo DF0300.</summary>
    public void SkipIfUnavailable() => Assert.SkipUnless(IsAvailable, Unavailable().Message);

    /// <summary>
    /// Deja el entorno como recién instalado: vacía las tablas de las extensiones bajo prueba (las de la plataforma no),
    /// olvida su instalación y vuelve a ejecutar Install y los upgrades. Útil entre pruebas de una fixture compartida.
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

    /// <summary>Las dependencias declaradas (<c>[Extension(Dependencies = …)]</c>) tienen que estar entre las extensiones del entorno.</summary>
    private static void CheckDependencies(IReadOnlyList<Assembly> extensions)
    {
        var ids = extensions.Select(a => a.GetCustomAttribute<ExtensionAttribute>()?.Id).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var assembly in extensions)
        {
            var declared = assembly.GetCustomAttribute<ExtensionAttribute>();
            // «id» o «id>=versión»: aquí solo cuenta que esté; la versión mínima la comprueba el compilador (DF0301).
            foreach (var dependency in declared?.Dependencies ?? [])
                if (ExtensionDependency.TryParse(dependency, out var parsed, out _) && !ids.Contains(parsed.Id))
                    throw new DotFoundryTestException(DotFoundryTestErrors.DependencyMissing,
                        $"Extension '{declared!.Id}' depends on '{dependency}': add it with options.AddExtension(…) before or after the extension under test.");
        }
    }

    /// <summary>Los permisos efectivos de unos conjuntos declarados en código (SUPER los da todos).</summary>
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

    /// <summary>Los servicios de la plataforma tal como los registra el host, sin Hangfire ni web, con la identidad de la sesión de prueba.</summary>
    private ServiceProvider BuildServices(string control)
    {
        var services = new ServiceCollection();
        var options = new PlatformOptions { EnvironmentDatabasePrefix = _database + "_", RunJobServer = false, BackupBeforeUpgrade = false };
        options.Extensions.AddRange(_options.Extensions);
        if (_options.ExtensionServices.Count > 0)
            options.ExtensionServiceOverrides = collection => { foreach (var configure in _options.ExtensionServices) configure(collection); };
        services.AddDotFoundryTestPlatform(options, control, _options.Clock, Path.Combine(Path.GetTempPath(), "dotfoundry-tests", _database), Jobs);
        foreach (var configure in _options.PlatformServices)
            configure(services);
        return services.BuildServiceProvider();
    }
}
