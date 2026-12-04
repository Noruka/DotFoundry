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
/// Los entornos cargados en este proceso. El plano de control (clientes y entornos) vive en la base de datos de la cadena de
/// conexión configurada; cada entorno de cliente es otra base de datos del mismo servidor, registrada en
/// <c>dotfoundry_control.environment</c>. Al arrancar se cargan los activos; el aprovisionador añade o quita los que crea o borra.
/// </summary>
public sealed class EnvironmentRegistry : IDisposable
{
    private IDisposable? _secrets;

    /// <summary>Quita su cifrado de los campos <c>[Secret]</c> (el contenedor lo desecha al cerrar el host).</summary>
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
        // Los campos [Secret] (03/12/2026, auditoría S-07) se cifran con las claves de Data Protection de la instancia.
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

    /// <summary>Cadena de conexión del plano de control; también es la conexión de administrador con la que se crean y borran bases de datos.</summary>
    public string ControlConnectionString { get; }

    /// <summary>El plano de control como entorno: clientes, entornos y Hangfire.</summary>
    public EnvironmentRuntime ControlPlane { get; }

    /// <summary>Los entornos de cliente cargados, ordenados por nombre.</summary>
    public IReadOnlyList<EnvironmentRuntime> Environments => _environments.Values.OrderBy(e => e.Name, StringComparer.Ordinal).ToList();

    /// <summary>
    /// El entorno al que entra una sesión que no ha elegido ninguno: el llamado <see cref="PlatformOptions.DefaultEnvironmentName"/>
    /// si existe; si no, el primer entorno de producción; si no hay ninguno, el plano de control.
    /// </summary>
    public EnvironmentRuntime Default =>
        Find(_options.DefaultEnvironmentName)
        ?? Environments.FirstOrDefault(e => e.Type == EnvironmentType.Production)
        ?? Environments.FirstOrDefault()
        ?? ControlPlane;

    /// <summary>Un entorno cargado por su nombre (también el plano de control), o null.</summary>
    public EnvironmentRuntime? Find(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (string.Equals(name, ControlPlane.Name, StringComparison.OrdinalIgnoreCase)) return ControlPlane;
        return _environments.GetValueOrDefault(name);
    }

    /// <summary>Al arrancar: prepara el plano de control y carga los entornos activos (uno que falle se registra y se salta).</summary>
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
                // Cualquier fallo de un entorno (base de datos, esquema, metadatos o código de una extensión) lo deja fuera
                // a él solo: el resto arranca y el centro de administración enseña el motivo (03/12/2026).
                _failures[environment.Name] = ex.GetBaseException().Message;
                _logger.LogError(ex, "Environment {Environment} could not be loaded and is skipped.", environment.Name);
            }
        }
        _logger.LogInformation("{Count} environment(s) loaded: {Names}.", _environments.Count, string.Join(", ", _environments.Keys.Order()));
    }

    private readonly ConcurrentDictionary<string, string> _failures = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Por qué no se cargó un entorno activo al arrancar (o al registrarlo), o null si está cargado o no se intentó. Lo
    /// enseña el centro de administración (03/12/2026).
    /// </summary>
    public string? FailureOf(string name) => _failures.GetValueOrDefault(name);

    /// <summary>Los entornos activos que no se pudieron cargar, con el motivo (para la salud y el centro de administración).</summary>
    public IReadOnlyDictionary<string, string> FailedEnvironments => _failures;

    /// <summary>Carga un entorno (sincroniza su esquema y sus paquetes instalados) y lo deja disponible para las sesiones.</summary>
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

    /// <summary>Quita un entorno de las sesiones (antes de borrar su base de datos) y cierra sus conexiones agrupadas.</summary>
    public void Remove(string name)
    {
        if (_environments.TryRemove(name, out var runtime))
            NpgsqlConnection.ClearPool(new NpgsqlConnection(runtime.ConnectionString));
    }

    /// <summary>
    /// La conexión de un entorno: la del plano de control apuntando a otra base de datos del mismo servidor. Cada entorno
    /// tiene su grupo de conexiones; sin tamaño en la cadena, como mucho <see cref="PlatformOptions.EnvironmentMaxPoolSize"/>
    /// (03/12/2026, hallazgo 11 del informe de solidez: con el valor por defecto de Npgsql, 100, dos entornos ocupados ya
    /// agotaban las 100 conexiones de PostgreSQL).
    /// </summary>
    public string ConnectionStringFor(string databaseName)
    {
        var builder = new NpgsqlConnectionStringBuilder(ControlConnectionString) { Database = databaseName };
        if (!new NpgsqlConnectionStringBuilder(ControlConnectionString).ContainsKey("Maximum Pool Size"))
            builder.MaxPoolSize = _options.EnvironmentMaxPoolSize;
        return builder.ConnectionString;
    }
}
