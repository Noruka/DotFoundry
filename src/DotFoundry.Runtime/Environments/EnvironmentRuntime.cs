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
/// An environment loaded in this process: its database, its current <see cref="MetadataModel"/> and its extension catalog
/// (those compiled with the host plus the packages installed in that database). The control plane is one more environment
/// (<see cref="IsControlPlane"/>) with its own tables. A scope's <c>DbContext</c>s come from here through
/// <see cref="EnvironmentDbContextFactory"/>.
/// </summary>
public sealed class EnvironmentRuntime : IEnvironmentDescriptor
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    internal EnvironmentRuntime(string name, EnvironmentType type, string customerCode, string connectionString, bool isControlPlane,
        IReadOnlyList<Assembly> baseAssemblies, IServiceScopeFactory scopes, ILoggerFactory loggers, SecretValues? secrets)
    {
        Name = name;
        Type = type;
        CustomerCode = customerCode;
        ConnectionString = connectionString;
        IsControlPlane = isControlPlane;
        _loggers = loggers;
        _secrets = secrets;
        // The host clock (a fake one in tests): extension code receives the same one through dependency injection.
        using (var scope = scopes.CreateScope())
        {
            _time = scope.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System;
            _overrides = scope.ServiceProvider.GetService<PlatformOptions>()?.ExtensionServiceOverrides;
            // The process-wide change log queue: each context hands it what it commits.
            _changeLog = scope.ServiceProvider.GetService<IChangeLogSink>();
            // Row locks and maximum lock wait.
            _locking = new LockingInterceptor(scope.ServiceProvider.GetService<PlatformOptions>()?.LockTimeout ?? TimeSpan.FromSeconds(10));
            // With quotas on, an organization over its storage for longer than the grace period only reads and deletes.
            if (!isControlPlane && scope.ServiceProvider.GetService<Quotas.QuotaState>() is { Enabled: true } quotas)
                _readOnly = new Quotas.ReadOnlyInterceptor(quotas, customerCode,
                    [typeof(ExtensionCatalog).Assembly, typeof(ControlPlaneExtension).Assembly, .. scope.ServiceProvider.GetService<PlatformOptions>()?.SystemExtensions ?? []]);
        }
        // Resolved on first use: the telemetry depends on the environment registry, which is building this runtime.
        _telemetry = new Lazy<Telemetry.ExtensionTelemetry?>(() =>
        {
            using var scope = scopes.CreateScope();
            return scope.ServiceProvider.GetService<Telemetry.ExtensionTelemetry>();
        });
        Models = new MetadataModelProvider(MetadataCompiler.Compile(baseAssemblies));
        Services = ExtensionServiceProvider.Build(Models.Current, loggers, _time, _overrides, () => _telemetry.Value);
        Catalog = new ExtensionCatalog(baseAssemblies, this, scopes, loggers.CreateLogger<ExtensionCatalog>());
    }

    private readonly ILoggerFactory _loggers;
    private readonly SecretValues? _secrets;
    private readonly TimeProvider _time;
    private readonly Action<IServiceCollection>? _overrides;
    private readonly IChangeLogSink? _changeLog;
    private readonly Lazy<Telemetry.ExtensionTelemetry?> _telemetry;
    private readonly LockingInterceptor _locking;
    private readonly Quotas.ReadOnlyInterceptor? _readOnly;

    /// <summary>The services registered by installed extensions (<c>IExtensionStartup</c>); replaced along with the model.</summary>
    public ExtensionServiceProvider Services { get; private set; }

    /// <summary>
    /// How long to wait before disposing the previous service container after a model change: work in progress (an action, a
    /// job) finishes with the services it started with.
    /// </summary>
    public static readonly TimeSpan PreviousServicesGrace = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Raised when a new model is published (an extension was installed, updated or uninstalled): open pages keep the
    /// metadata they were rendered with and the application asks to reload.
    /// </summary>
    public event Action? ModelReplaced;

    /// <summary>
    /// Raised after a company of this environment is created, deleted, renamed or finishes copying, so every open
    /// session (the company picker of each tab) refreshes its list without a reload. In-process: it reaches the circuits
    /// served by this host.
    /// </summary>
    public event Action? CompaniesChanged;

    /// <summary>Raises <see cref="CompaniesChanged"/>; a failing listener does not affect the others or the caller.</summary>
    public void NotifyCompaniesChanged()
    {
        if (CompaniesChanged is not { } listeners)
            return;
        foreach (var listener in listeners.GetInvocationList().Cast<Action>())
        {
            try
            {
                listener();
            }
            catch (Exception ex)
            {
                _loggers.CreateLogger<EnvironmentRuntime>().LogWarning(ex, "A listener of the company changes of {Environment} failed.", Name);
            }
        }
    }

    /// <summary>
    /// Publishes a new model and rebuilds the extensions' service container; the previous one is disposed after
    /// <see cref="PreviousServicesGrace"/>.
    /// </summary>
    public Task ReplaceModelAsync(MetadataModel model)
    {
        var previous = Services;
        Models.Replace(model);
        Services = ExtensionServiceProvider.Build(model, _loggers, _time, _overrides, () => _telemetry.Value);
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
    /// What failed while starting the environment without preventing it (an extension install or upgrade step), for the admin
    /// center; empty if everything went well.
    /// </summary>
    public IReadOnlyList<string> Issues { get; private set; } = [];

    /// <summary>Unique environment name; the control plane's is <see cref="PlatformOptions.ControlEnvironmentName"/>.</summary>
    public string Name { get; }
    public EnvironmentType Type { get; }
    public string CustomerCode { get; }
    public string ConnectionString { get; }
    public bool IsControlPlane { get; }

    /// <summary>
    /// The environment's time zone (IANA identifier), for work that runs without a browser; null means the platform's. Set by
    /// the registry on load and by the *Environments* page when changed.
    /// </summary>
    public string? TimeZone { get; set; }

    /// <summary>The environment's database; also names its prefix in file storage.</summary>
    public string DatabaseName => new Npgsql.NpgsqlConnectionStringBuilder(ConnectionString).Database ?? Name;

    /// <summary>The environment's current model; the catalog replaces it when an extension is installed or uninstalled.</summary>
    public MetadataModelProvider Models { get; }
    public ExtensionCatalog Catalog { get; }

    /// <summary>A <c>DbContext</c> on this environment's database, with the hooks interceptor of the requesting scope.</summary>
    public PlatformDbContext CreateContext(EntityHooksInterceptor interceptor, ICompanyContext? company = null)
    {
        var builder = new DbContextOptionsBuilder<PlatformDbContext>()
            .UseNpgsql(ConnectionString)
            .ReplaceService<IModelCacheKeyFactory, FingerprintModelCacheKeyFactory>()
            .AddInterceptors(interceptor, ChangeLogTransactionInterceptor.Instance, WriteTrackingInterceptor.Instance, _locking, LockingInterceptor.Queries, DotFoundry.Data.Querying.CalculatedFieldsQueries.Instance, Debugging.DebugSqlInterceptor.Instance,
                Telemetry.LongRunningQueryInterceptor.Instance, ClosedSessionInterceptor.Instance);
        if (_readOnly is not null)
            builder.AddInterceptors(_readOnly);
        var options = builder.Options;
        return new PlatformDbContext(options, Models, company)
        {
            FieldValidation = Extensibility.CodeFieldValidation.Instance,
            ComputedFields = Extensibility.CodeComputedFields.Instance,
            Numbering = NumberSeries.NumberSeriesKeys.Instance,
            Attachments = Storage.StoredFileAttachments.Instance,
            ChangeLog = _changeLog,
            Secrets = _secrets,
            ProtectedErrors = _protectedErrors ??= new ProtectedErrors(_loggers.CreateLogger<ProtectedErrors>()),
        };
    }

    private ProtectedErrors? _protectedErrors;

    /// <summary>
    /// What schema synchronization would do with <paramref name="candidate"/> instead of the current model, without changing
    /// anything (package validation). The context does not share EF Core's internal service provider: its model cache is
    /// discarded with it, so it does not hold on to types from the package's load context, which is unloaded after validation.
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
    /// A service scope whose session points to this environment (no company unless <paramref name="company"/>) for jobs and
    /// platform tasks: the system acts unless the work impersonates its requester (<see cref="Security.IUserImpersonation"/>).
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
    /// First call: synchronizes the database schema with the model (additions only) and loads the installed packages.
    /// Subsequent calls do nothing. If it fails, the environment stays unavailable and the exception reaches the caller.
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
            // Install and upgrade steps, recurring jobs and permission sets of whatever was loaded. A failing step does not prevent
            // startup: it is recorded in Issues and in the package report, and retried on the next startup.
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
/// A scope's session: which environment and company it acts in. In Blazor Server the app root sets it when the circuit
/// opens (session cookies); in a job the job sets it; with nothing set, the default environment without a company is used
/// so platform tools keep working.
/// </summary>
public sealed class EnvironmentAccessor(EnvironmentRegistry registry) : ITenantContext, ICompanyContext
{
    private EnvironmentRuntime? _current;

    /// <summary>The current environment; without an explicit selection, the platform's default environment.</summary>
    public EnvironmentRuntime Current => _current ?? registry.Default;

    /// <summary>Whether the session explicitly chose an environment.</summary>
    public bool HasSelection => _current is not null;

    public string? CompanyName { get; private set; }

    public void Use(EnvironmentRuntime runtime, string? company)
    {
        _current = runtime;
        CompanyName = company;
    }

    string ITenantContext.TenantId => Current.Name;
}

/// <summary>The scope's <c>DbContext</c> factory: the context points to the session's environment and company.</summary>
public sealed class EnvironmentDbContextFactory(EnvironmentAccessor accessor, EntityHooksInterceptor interceptor, Debugging.ExecutionOrigin? origin = null) : IDbContextFactory<PlatformDbContext>
{
    public PlatformDbContext CreateDbContext()
    {
        var context = accessor.Current.CreateContext(interceptor, accessor);
        context.SessionClosed = origin?.Closed ?? CancellationToken.None;
        return context;
    }
}
