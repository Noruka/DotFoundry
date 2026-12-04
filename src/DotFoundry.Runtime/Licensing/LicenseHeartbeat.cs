using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Licensing;
using DotFoundry.Runtime.Environments;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Licensing;

/// <summary>
/// La comprobación de licencias de los entornos (24/11/2026):
/// envía al licenciador las extensiones instaladas del entorno, guarda su respuesta en
/// <c>dotfoundry_control.environment_license</c> y abre o cierra el periodo de gracia sin licencia base. Corre cada día para
/// todos los entornos, al instalar una extensión, al crear o copiar un entorno y con la acción «Check licenses now».
/// Sin licenciador registrado no hace nada. Singleton.
/// </summary>
public sealed class LicenseHeartbeat(
    EnvironmentRegistry registry,
    LicensingState state,
    IEnumerable<ILicenseChecker> checkers,
    LicensingOptions options,
    PlatformOptions platform,
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<LicenseHeartbeat> logger)
{
    public const string RecurringJobId = "dotfoundry:license-check";
    public const string GraceJobId = "dotfoundry:license-grace";

    private readonly ILicenseChecker? _checker = checkers.LastOrDefault();

    /// <summary>Si hay licenciador registrado.</summary>
    public bool IsEnabled => _checker is not null;

    /// <summary>Comprueba todos los entornos de cliente cargados (el job diario).</summary>
    [Hangfire.AutomaticRetry(Attempts = 0)]
    public async Task CheckAllAsync(CancellationToken cancellationToken)
    {
        if (_checker is null) return;
        foreach (var runtime in registry.Environments.Where(e => !e.IsControlPlane))
            await CheckAsync(runtime.Name, cancellationToken);
    }

    /// <summary>Comprueba un entorno. Un fallo queda en <see cref="EnvironmentLicense.LastError"/> y se sigue con la última respuesta válida.</summary>
    [Hangfire.AutomaticRetry(Attempts = 0)]
    public async Task<EnvironmentLicenseSnapshot> CheckAsync(string environmentName, CancellationToken cancellationToken)
    {
        if (_checker is null || registry.Find(environmentName) is not { IsControlPlane: false } runtime)
            return EnvironmentLicenseSnapshot.Empty(environmentName);
        var now = time.GetUtcNow();
        LicenseCheckResult? result = null;
        string? error = null;
        try
        {
            result = await _checker.CheckAsync(await RequestAsync(runtime, cancellationToken), cancellationToken);
        }
        catch (LicenseCheckException ex)
        {
            error = ex.Message;
            if (ex.Transient)
                logger.LogWarning("License check of {Environment} failed: {Error}", environmentName, ex.Message);
            else
                logger.LogError("License check of {Environment} was rejected ({Code}): {Error}", environmentName, LicensingErrors.CheckRejected, ex.Message);
        }

        await using (var scope = registry.ControlPlane.CreateScope(scopes))
        await using (var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken))
        {
            await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
            {
                var row = await db.Set<EnvironmentLicense>().FirstOrDefaultAsync(l => l.EnvironmentName == environmentName, cancellationToken);
                if (row is null)
                {
                    row = new EnvironmentLicense { EnvironmentName = environmentName };
                    db.Add(row);
                }
                row.AttemptedAt = now;
                row.LastError = error;
                if (result is not null)
                {
                    row.CheckedAt = result.CheckedAt;
                    row.OrganizationId = result.OrganizationId;
                    row.Products = LicensedProducts.Serialize(result.Products);
                    row.Token = result.Token;
                    var environment = await db.Set<TenantEnvironment>().FirstOrDefaultAsync(e => e.Name == environmentName, cancellationToken);
                    if (environment is not null)
                    {
                        var grace = GraceUntil(environment.LicenseGraceUntil, BaseStatus(result), now, options.GraceDays);
                        if (grace is not null && environment.LicenseGraceUntil is null)
                            logger.LogWarning("Environment {Environment} has no valid base license and will be deleted on {GraceUntil:d} ({Code}).", environmentName, grace, LicensingErrors.Grace);
                        environment.LicenseGraceUntil = grace;
                    }
                }
            }, cancellationToken);
        }
        state.InvalidateLicense(environmentName);
        return state.License(environmentName);
    }

    /// <summary>
    /// Borra los entornos cuyo periodo de gracia sin licencia base ya pasó (Shiruka, 24/11/2026). El job diario, después de
    /// la comprobación.
    /// </summary>
    [Hangfire.AutomaticRetry(Attempts = 0)]
    public async Task SweepGraceAsync(CancellationToken cancellationToken)
    {
        if (_checker is null) return;
        var now = time.GetUtcNow();
        List<string> expired;
        await using (var scope = registry.ControlPlane.CreateScope(scopes))
        await using (var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken))
            expired = await context.Set<TenantEnvironment>().AsNoTracking()
                .Where(e => e.LicenseGraceUntil != null && e.LicenseGraceUntil <= now && e.State == EnvironmentState.Active)
                .Select(e => e.Name).ToListAsync(cancellationToken);
        foreach (var name in expired)
        {
            logger.LogWarning("Environment {Environment} has had no base license for {Days} days and is deleted.", name, options.GraceDays);
            await using var scope = registry.ControlPlane.CreateScope(scopes);
            await scope.ServiceProvider.GetRequiredService<ControlPlaneService>().RequestDeleteAsync(name, cancellationToken);
        }
    }

    /// <summary>
    /// El nuevo fin del periodo de gracia: se abre (si no lo estaba) cuando el licenciador dice que la licencia base venció
    /// o se bloqueó, se cierra cuando vuelve a valer y no cambia si no hay licencia base o el estado aún no está decidido
    /// (pendiente): un fallo del licenciador no debe borrar un entorno.
    /// </summary>
    public static DateTimeOffset? GraceUntil(DateTimeOffset? current, LicenseStatus? baseStatus, DateTimeOffset now, int graceDays) => baseStatus switch
    {
        null => current,
        LicenseStatus.Active or LicenseStatus.Trial or LicenseStatus.Free => null,
        LicenseStatus.Expired or LicenseStatus.Blocked => current ?? now.AddDays(graceDays),
        _ => current,
    };

    private LicenseStatus? BaseStatus(LicenseCheckResult result)
    {
        if (string.IsNullOrWhiteSpace(options.BaseProduct)) return null;
        var found = result.Products.FirstOrDefault(p => string.Equals(p.Product, options.BaseProduct, StringComparison.OrdinalIgnoreCase));
        if (found is null) return null;
        return found.Status is LicenseStatus.Active or LicenseStatus.Trial or LicenseStatus.Free && found.ValidUntil is { } until && until <= result.CheckedAt
            ? LicenseStatus.Expired
            : found.Status;
    }

    /// <summary>Lo que se envía de un entorno: su cliente, si es sandbox, las extensiones instaladas que no son del sistema y sus empresas.</summary>
    private async Task<LicenseCheckRequest> RequestAsync(EnvironmentRuntime runtime, CancellationToken cancellationToken)
    {
        var system = new HashSet<System.Reflection.Assembly>(platform.SystemExtensions) { typeof(Extensions.ExtensionCatalog).Assembly, typeof(ControlPlaneExtension).Assembly };
        var apps = runtime.Models.Current.Extensions
            .Where(e => !system.Contains(e.Assembly))
            .Select(e => new LicenseCheckApp(e.Id, e.Name, string.Empty, e.Version.ToString(), e.LicenseProduct))
            .OrderBy(a => a.AppId, StringComparer.Ordinal)
            .ToList();
        int companies;
        await using (var scope = runtime.CreateScope(scopes))
        await using (var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken))
            companies = await context.Set<Company>().CountAsync(cancellationToken);
        state.InvalidateCustomers();
        var customer = state.Customer(runtime.CustomerCode);
        return new LicenseCheckRequest(runtime.Name, runtime.CustomerCode, customer?.OrganizationId, runtime.Type == EnvironmentType.Sandbox, apps, companies);
    }

    /// <summary>
    /// Encola la comprobación de un entorno si hay licenciador: después de instalar o desinstalar una extensión y de crear o
    /// copiar un entorno, para no esperar al latido diario.
    /// </summary>
    public static void Enqueue(IServiceProvider services, string environment)
    {
        if (services.GetService<LicensingState>() is { Enabled: true })
            services.GetService<IBackgroundJobClient>()?.Enqueue<LicenseJobs>(job => job.CheckAsync(environment, CancellationToken.None));
    }

    /// <summary>El texto del estado para avisos: «Trial until 30/11/2026».</summary>
    public static string Describe(ExtensionLicense license) => license.ValidUntil is { } until && license.Status is LicenseStatus.Trial or LicenseStatus.Free
        ? T("{0} until {1:d}", T(license.Status.ToString()), until)
        : T(license.Status.ToString());
}

/// <summary>Los jobs del licenciamiento para Hangfire: la comprobación de un entorno, en la cola de entornos.</summary>
public sealed class LicenseJobs(LicenseHeartbeat heartbeat)
{
    [Hangfire.Queue(EnvironmentJobs.Queue), Hangfire.AutomaticRetry(Attempts = 0)]
    public Task CheckAsync(string environment, CancellationToken cancellationToken) => heartbeat.CheckAsync(environment, cancellationToken);
}
