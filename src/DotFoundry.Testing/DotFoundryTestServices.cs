using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Api.Webhooks;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Runtime.Security;
using DotFoundry.Security;

namespace DotFoundry.Testing;

/// <summary>
/// Los servicios de la plataforma tal como los registra <c>AddDotFoundryPlatform</c>, sin Hangfire ni web: el plano de control
/// es la base de la prueba y los entornos se crean como bases con su nombre como prefijo. Quién actúa (usuario y permisos)
/// lo fija cada ámbito de sesión de prueba; sin fijar, el usuario de desarrollo con todos los permisos. Lo usan
/// <see cref="DotFoundryTestEnvironment"/> y las pruebas de la propia plataforma.
/// </summary>
public static class DotFoundryTestServices
{
    /// <param name="services">El contenedor que se rellena.</param>
    /// <param name="options">Las opciones de la plataforma (extensiones, prefijo de las bases de los entornos).</param>
    /// <param name="controlConnectionString">La base del plano de control.</param>
    /// <param name="clock">El reloj de la plataforma y de las extensiones.</param>
    /// <param name="storagePath">La carpeta de los archivos (disco local).</param>
    /// <param name="jobs">Dónde anotar los jobs encolados; null, el cliente de Hangfire que no encola nada.</param>
    public static IServiceCollection AddDotFoundryTestPlatform(this IServiceCollection services, PlatformOptions options, string controlConnectionString,
        TimeProvider clock, string storagePath, TestJobScheduler? jobs = null)
    {
        services.AddSingleton(options);
        services.AddSingleton(clock);
        services.AddLogging();
        services.AddDataProtection();
        services.AddSingleton(provider => new EnvironmentRegistry(options, controlConnectionString, provider.GetRequiredService<IServiceScopeFactory>(), provider.GetRequiredService<ILoggerFactory>()));
        services.AddSingleton<EnvironmentProvisioner>();
        services.AddSingleton<EnvironmentSnapshots>();
        services.AddSingleton<ExtensionValidator>();
        services.AddScoped<EnvironmentAccessor>();
        services.AddScoped<ITenantContext>(provider => provider.GetRequiredService<EnvironmentAccessor>());
        services.AddScoped<ICompanyContext>(provider => provider.GetRequiredService<EnvironmentAccessor>());
        services.AddScoped<IMetadataModelProvider>(provider => provider.GetRequiredService<EnvironmentAccessor>().Current.Models);
        services.AddScoped(provider => provider.GetRequiredService<EnvironmentAccessor>().Current.Catalog);
        services.AddScoped<IDbContextFactory<PlatformDbContext>, EnvironmentDbContextFactory>();
        // Quién actúa y con qué permisos: lo fija cada sesión de prueba; los ámbitos de la plataforma (jobs, instalación) lo pueden todo.
        services.AddScoped<TestIdentityHolder>();
        services.AddScoped<ICurrentUser>(provider => provider.GetRequiredService<TestIdentityHolder>().Identity.User);
        services.AddScoped<IPermissions>(provider => provider.GetRequiredService<TestIdentityHolder>().Identity.Permissions);
        services.AddScoped<EntityHooksInterceptor>();
        services.AddScoped<SchemaSynchronizer>(provider => new SchemaSynchronizer(
            provider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContext(), provider.GetRequiredService<ILogger<SchemaSynchronizer>>()));
        services.AddScoped<TableService>();
        services.AddScoped<TableSources>();
        services.AddScoped<ExtensionValidationJob>();
        services.AddScoped<ExtensionPackageService>();
        services.AddScoped<EnvironmentJobs>();
        services.AddScoped<ControlPlaneService>();
        // Centro de administración (26/11/2026): miembros de las organizaciones y su estado de licencias (sin licenciador).
        services.AddSingleton<OrganizationMembers>();
        services.AddSingleton<DotFoundry.Runtime.Licensing.LicensingState>();
        services.AddSingleton(new DotFoundry.Runtime.Licensing.LicensingOptions());
        services.AddScoped<IAdminCenterAccess, AllowAllAdminCenterAccess>();
        services.AddScoped<CompanyService>();
        services.AddScoped<CompanyCopier>();
        services.AddScoped<CompanyJobs>();
        services.AddScoped<EventDispatcher>();
        services.AddScoped<IEntityEventDispatcher>(provider => provider.GetRequiredService<EventDispatcher>());
        services.AddScoped<DotFoundry.Events.IEventPublisher>(provider => provider.GetRequiredService<EventDispatcher>());
        if (jobs is null)
            services.AddScoped<DotFoundry.Jobs.IJobScheduler, HangfireJobScheduler>();
        else
        {
            services.AddSingleton(jobs);
            services.AddScoped<DotFoundry.Jobs.IJobScheduler>(provider => jobs.For(provider.GetRequiredService<EnvironmentAccessor>().CompanyName));
        }
        services.AddScoped<ExtensionJobRunner>();
        services.AddScoped<DotFoundry.Runtime.Actions.PageActionRunner>();
        services.AddScoped<DotFoundry.Runtime.Pages.PageRecordsRunner>();
        // Preguntas al usuario y triggers de página (03/12/2026): sin superficie hasta que la prueba da respuestas (TestSession.Answer).
        services.AddScoped<DotFoundry.Runtime.Dialogs.DialogPresenter>();
        services.AddScoped<DotFoundry.Runtime.Pages.PageStateStore>();
        services.AddScoped<DotFoundry.Runtime.Pages.PageTriggerRunner>();
        services.AddScoped<DotFoundry.Runtime.Pages.WizardRunner>();
        services.AddScoped<DotFoundry.Runtime.Pages.WorksheetService>();
        services.AddScoped<DotFoundry.Runtime.Extensibility.ComputedFieldsRunner>();
        services.AddScoped<DotFoundry.Runtime.Api.ApiService>();
        services.AddScoped<DotFoundry.Runtime.Planning.PlanningService>();
        // Excel en las listas: sin motor (lo añade AddDotFoundryReporting), las listas no lo ofrecen.
        services.AddSingleton(new DotFoundry.Runtime.Excel.ExcelLimits());
        services.AddScoped<DotFoundry.Runtime.Excel.ExcelListService>();
        services.AddScoped<DotFoundry.Files.IExcelExport, DotFoundry.Runtime.Excel.ExcelExport>();
        services.AddScoped<DotFoundry.Runtime.Actions.IPageActionAuthorizer>(provider => new DotFoundry.Security.Services.PermissionActionAuthorizer(provider.GetRequiredService<IPermissions>()));
        // Una entrada de la cola corre como quien la puso preparada; en las pruebas no hay usuarios que suplantar.
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<DotFoundry.Runtime.Security.IUserImpersonation, DotFoundry.Runtime.Security.NoUserImpersonation>(services);
        DotFoundry.Runtime.JobQueue.JobQueueServiceCollectionExtensions.AddDotFoundryJobQueue(services, new DotFoundry.Runtime.JobQueue.JobQueueOptions(), dispatch: false);
        services.AddSingleton<ExtensionLifecycleRunner>();
        services.AddSingleton<IPermissionSetSync, NoPermissionSetSync>();
        services.AddSingleton<Hangfire.IBackgroundJobClient, NoBackgroundJobs>();
        // Archivos en una carpeta temporal propia de la base de datos de la prueba (disco local, como en desarrollo).
        var storage = new DotFoundry.Runtime.Storage.StorageOptions { LocalPath = storagePath };
        services.AddSingleton(storage);
        services.AddSingleton<DotFoundry.Runtime.Storage.IBlobStore>(new DotFoundry.Runtime.Storage.LocalDiskBlobStore(storage.LocalPath));
        services.AddScoped(provider => new DotFoundry.Runtime.Storage.FileStorage(provider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(),
            provider.GetRequiredService<DotFoundry.Runtime.Storage.IBlobStore>(), storage, provider.GetRequiredService<EnvironmentAccessor>().Current.DatabaseName,
            provider.GetService<IPermissions>(), provider.GetService<DotFoundry.Extensions.ICurrentUser>()));
        services.AddScoped<DotFoundry.Files.IFileStorage>(provider => provider.GetRequiredService<DotFoundry.Runtime.Storage.FileStorage>());
        services.AddSingleton<DotFoundry.Runtime.Storage.StorageCleanup>();
        // Registro de cambios sin el servicio de fondo: lo escribe IChangeLog.FlushAsync (la prueba decide cuándo).
        DotFoundry.Runtime.ChangeLog.ChangeLogServiceCollectionExtensions.AddDotFoundryChangeLog(services, runWriter: false);
        // Webhooks de la API sin el servicio de fondo (una prueba llama a WebhookDispatcher.RunOnceAsync); receptores de prueba
        // en http y con nombres inventados, que nunca se resuelven (cada prueba sustituye el manejador HTTP).
        services.AddDotFoundryWebhooks(new DotFoundry.Runtime.Api.Webhooks.WebhookOptions { AllowHttp = true }, dispatch: false);
        DotFoundry.Runtime.Http.OutboundHttpServiceCollectionExtensions.AddDotFoundryOutboundHttp(services, new DotFoundry.Runtime.Http.OutboundOptions());
        // Correo sin el servicio de fondo: una prueba llama a EmailDispatcher.RunOnceAsync (o RunAsync de su entorno).
        DotFoundry.Runtime.Email.EmailServiceCollectionExtensions.AddDotFoundryEmail(services, new DotFoundry.Runtime.Email.EmailOptions(), dispatch: false);
        return services;
    }

    /// <summary>Fija quién actúa en un ámbito: su usuario y sus permisos (los de la plataforma, sin llamar, son todos).</summary>
    public static void UseIdentity(IServiceProvider scope, ICurrentUser user, IPermissions? permissions = null)
        => scope.GetRequiredService<TestIdentityHolder>().Identity = new TestIdentity(user, permissions ?? AllowAllPermissions.Instance);

    /// <summary>Un cliente de Hangfire que no encola nada: en las pruebas, los jobs se ejecutan a mano.</summary>
    private sealed class NoBackgroundJobs : Hangfire.IBackgroundJobClient
    {
        public string Create(Hangfire.Common.Job job, Hangfire.States.IState state) => Guid.NewGuid().ToString("N");
        public bool ChangeState(string jobId, Hangfire.States.IState state, string expectedState) => true;
    }
}
