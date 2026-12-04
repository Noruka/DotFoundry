using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Runtime.Extensions;

namespace DotFoundry.Runtime.Environments;

/// <summary>
/// Un entorno cargado en este proceso: su base de datos, su <see cref="MetadataModel"/> vigente y su catálogo de
/// extensiones (las compiladas con el host más los paquetes instalados en esa base de datos). El plano de control es un
/// entorno más (<see cref="IsControlPlane"/>) con sus propias tablas. Los <c>DbContext</c> de un ámbito salen de aquí a
/// través de <see cref="EnvironmentDbContextFactory"/>.
/// </summary>
public sealed class EnvironmentRuntime
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    internal EnvironmentRuntime(string name, EnvironmentType type, string customerCode, string connectionString, bool isControlPlane,
        IReadOnlyList<Assembly> baseAssemblies, IServiceScopeFactory scopes, ILoggerFactory loggers)
    {
        Name = name;
        Type = type;
        CustomerCode = customerCode;
        ConnectionString = connectionString;
        IsControlPlane = isControlPlane;
        _loggers = loggers;
        // El reloj del host (en las pruebas, uno falso): el código de las extensiones recibe el mismo por inyección (15/10/2026).
        using (var scope = scopes.CreateScope())
        {
            _time = scope.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System;
            _overrides = scope.ServiceProvider.GetService<PlatformOptions>()?.ExtensionServiceOverrides;
            // La cola del registro de cambios del proceso: cada contexto le entrega lo que confirma (20/11/2026).
            _changeLog = scope.ServiceProvider.GetService<IChangeLogSink>();
            // Bloqueos de filas y espera máxima de un bloqueo (03/12/2026).
            _locking = new LockingInterceptor(scope.ServiceProvider.GetService<PlatformOptions>()?.LockTimeout ?? TimeSpan.FromSeconds(10));
        }
        Models = new MetadataModelProvider(MetadataCompiler.Compile(baseAssemblies));
        Services = ExtensionServiceProvider.Build(Models.Current, loggers, _time, _overrides);
        Catalog = new ExtensionCatalog(baseAssemblies, this, scopes, loggers.CreateLogger<ExtensionCatalog>());
    }

    private readonly ILoggerFactory _loggers;
    private readonly TimeProvider _time;
    private readonly Action<IServiceCollection>? _overrides;
    private readonly IChangeLogSink? _changeLog;
    private readonly LockingInterceptor _locking;

    /// <summary>Los servicios registrados por las extensiones instaladas (<c>IExtensionStartup</c>); se sustituyen con el modelo.</summary>
    public ExtensionServiceProvider Services { get; private set; }

    /// <summary>
    /// Cuánto se espera para liberar el contenedor de servicios anterior tras cambiar el modelo: lo que estaba en curso
    /// (una acción, un job) termina con los servicios que empezó (hallazgo 18 del informe de solidez, 03/12/2026).
    /// </summary>
    public static readonly TimeSpan PreviousServicesGrace = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Avisa de que se publicó un modelo nuevo (se instaló, actualizó o desinstaló una extensión): las páginas abiertas
    /// conservan los metadatos con los que se pintaron y la aplicación pide recargar.
    /// </summary>
    public event Action? ModelReplaced;

    /// <summary>
    /// Publica un modelo nuevo y reconstruye el contenedor de servicios de las extensiones; el anterior se libera pasado
    /// <see cref="PreviousServicesGrace"/>.
    /// </summary>
    public Task ReplaceModelAsync(MetadataModel model)
    {
        var previous = Services;
        Models.Replace(model);
        Services = ExtensionServiceProvider.Build(model, _loggers, _time, _overrides);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(PreviousServicesGrace);
                await previous.DisposeAsync();
            }
            catch (Exception ex)
            {
                _loggers.CreateLogger<EnvironmentRuntime>().LogWarning(ex, "The previous extension services of {Environment} could not be released.", Name);
            }
        });
        try
        {
            ModelReplaced?.Invoke();
        }
        catch (Exception ex)
        {
            _loggers.CreateLogger<EnvironmentRuntime>().LogWarning(ex, "A listener of the model change of {Environment} failed.", Name);
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Lo que falló al arrancar el entorno sin impedirlo (un paso de instalación o actualización de una extensión), para el
    /// centro de administración; vacío si todo fue bien (03/12/2026).
    /// </summary>
    public IReadOnlyList<string> Issues { get; private set; } = [];

    /// <summary>Nombre único del entorno; el del plano de control es <see cref="PlatformOptions.ControlEnvironmentName"/>.</summary>
    public string Name { get; }
    public EnvironmentType Type { get; }
    public string CustomerCode { get; }
    public string ConnectionString { get; }
    public bool IsControlPlane { get; }

    /// <summary>
    /// La zona horaria del entorno (identificador IANA), para lo que corre sin navegador; null, la de la plataforma. La fija
    /// el registro al cargarlo y la página *Environments* al cambiarla.
    /// </summary>
    public string? TimeZone { get; set; }

    /// <summary>La base de datos del entorno; también nombra su prefijo en el almacenamiento de archivos.</summary>
    public string DatabaseName => new Npgsql.NpgsqlConnectionStringBuilder(ConnectionString).Database ?? Name;

    /// <summary>El modelo vigente de este entorno; el catálogo lo sustituye al instalar o desinstalar una extensión.</summary>
    public MetadataModelProvider Models { get; }
    public ExtensionCatalog Catalog { get; }

    /// <summary>Un <c>DbContext</c> sobre la base de datos de este entorno, con el interceptor de ganchos del ámbito que lo pide.</summary>
    public PlatformDbContext CreateContext(EntityHooksInterceptor interceptor, ICompanyContext? company = null)
    {
        var options = new DbContextOptionsBuilder<PlatformDbContext>()
            .UseNpgsql(ConnectionString)
            .ReplaceService<IModelCacheKeyFactory, FingerprintModelCacheKeyFactory>()
            .AddInterceptors(interceptor, ChangeLogTransactionInterceptor.Instance, WriteTrackingInterceptor.Instance, _locking, LockingInterceptor.Queries, DotFoundry.Data.Querying.CalculatedFieldsQueries.Instance)
            .Options;
        return new PlatformDbContext(options, Models, company)
        {
            FieldValidation = Extensibility.CodeFieldValidation.Instance,
            ComputedFields = Extensibility.CodeComputedFields.Instance,
            Numbering = NumberSeries.NumberSeriesKeys.Instance,
            Attachments = Storage.StoredFileAttachments.Instance,
            ChangeLog = _changeLog,
        };
    }

    /// <summary>
    /// Lo que haría la sincronización del esquema con <paramref name="candidate"/> en lugar del modelo vigente, sin cambiar
    /// nada (la validación de un paquete, punto 5.2). El contexto no comparte el proveedor interno de EF Core: su caché de
    /// modelos se tira con él, así no retiene los tipos del contexto de carga del paquete, que se descarga al validar.
    /// </summary>
    public async Task<SchemaPlan> PlanSchemaAsync(MetadataModel candidate, CancellationToken cancellationToken = default)
    {
        var options = new DbContextOptionsBuilder<PlatformDbContext>()
            .UseNpgsql(ConnectionString)
            .ReplaceService<IModelCacheKeyFactory, FingerprintModelCacheKeyFactory>()
            .EnableServiceProviderCaching(false)
            .Options;
        await using var context = new PlatformDbContext(options, new MetadataModelProvider(candidate));
        return await new SchemaSynchronizer(context, Microsoft.Extensions.Logging.Abstractions.NullLogger<SchemaSynchronizer>.Instance).PlanAsync(cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Un ámbito de servicios cuya sesión apunta a este entorno (sin empresa salvo <paramref name="company"/>) para jobs y
    /// tareas de plataforma: actúa el sistema salvo que el trabajo suplante a quien lo pidió (<see cref="Security.IUserImpersonation"/>).
    /// </summary>
    public AsyncServiceScope CreateScope(IServiceScopeFactory scopes, string? company = null)
    {
        var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EnvironmentAccessor>().Use(this, company);
        if (scope.ServiceProvider.GetService<Security.ScopeIdentity>() is { } identity)
            identity.IsSystem = true;
        return scope;
    }

    /// <summary>
    /// Primera vez: sincroniza el esquema de la base de datos con el modelo (solo añadidos) y carga los paquetes instalados.
    /// Las siguientes llamadas no hacen nada. Si falla, el entorno no queda disponible y la excepción llega a quien lo pidió.
    /// </summary>
    public async Task InitializeAsync(IServiceScopeFactory scopes, CancellationToken cancellationToken = default)
    {
        if (_initialized) return;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_initialized) return;
            await using (var scope = CreateScope(scopes))
            {
                await scope.ServiceProvider.GetRequiredService<SchemaSynchronizer>().SynchronizeAsync(cancellationToken: cancellationToken);
            }
            await Catalog.LoadInstalledAsync(cancellationToken);
            // Pasos de instalación y actualización, jobs recurrentes y conjuntos de permisos de lo que haya cargado.
            // Un paso que falla no impide arrancar (03/12/2026): queda en Issues y en el informe del paquete, y se reintenta en el siguiente arranque.
            IReadOnlyList<ExtensionLifecycleException> failures;
            await using (var scope = CreateScope(scopes))
            {
                failures = await scope.ServiceProvider.GetRequiredService<ExtensionLifecycleRunner>().ReconcileAsync(this, cancellationToken, tolerant: true);
            }
            Issues = [.. failures.Select(f => f.Message)];
            foreach (var failure in failures)
                await Catalog.ReportAsync(failure.ExtensionId, "ERR Startup: " + failure.Message, cancellationToken);
            _initialized = true;
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>
/// La sesión de un ámbito: en qué entorno y en qué empresa actúa. En Blazor Server la fija la raíz de la aplicación al
/// abrir el circuito (cookies de la sesión); en un job la fija el propio job; sin nada fijado se usa el entorno por defecto
/// sin empresa, para que las herramientas de plataforma sigan funcionando.
/// </summary>
public sealed class EnvironmentAccessor(EnvironmentRegistry registry) : ITenantContext, ICompanyContext
{
    private EnvironmentRuntime? _current;

    /// <summary>El entorno actual; sin selección explícita, el entorno por defecto de la plataforma.</summary>
    public EnvironmentRuntime Current => _current ?? registry.Default;

    /// <summary>Si la sesión ha elegido un entorno explícitamente.</summary>
    public bool HasSelection => _current is not null;

    public string? CompanyName { get; private set; }

    public void Use(EnvironmentRuntime runtime, string? company)
    {
        _current = runtime;
        CompanyName = company;
    }

    string ITenantContext.TenantId => Current.Name;
}

/// <summary>Factoría de <c>DbContext</c> del ámbito: el contexto apunta al entorno y a la empresa de la sesión.</summary>
public sealed class EnvironmentDbContextFactory(EnvironmentAccessor accessor, EntityHooksInterceptor interceptor) : IDbContextFactory<PlatformDbContext>
{
    public PlatformDbContext CreateDbContext() => accessor.Current.CreateContext(interceptor, accessor);
}
