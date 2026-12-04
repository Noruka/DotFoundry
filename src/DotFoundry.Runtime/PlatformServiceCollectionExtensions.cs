using Hangfire;
using Hangfire.PostgreSql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.Api.Webhooks;
using DotFoundry.Runtime.ChangeLog;
using DotFoundry.Events;
using DotFoundry.Jobs;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Runtime.Extensions.Gallery;
using DotFoundry.Runtime.Security;
using DotFoundry.Security;

namespace DotFoundry.Runtime;

public static class PlatformServiceCollectionExtensions
{
    /// <summary>
    /// Registra la plataforma: el registro de entornos (el plano de control en la base de datos configurada y una base de
    /// datos por entorno de cliente), la sesión (entorno y empresa) por ámbito, el <see cref="PlatformDbContext"/> del entorno
    /// de la sesión con el interceptor de ganchos, el sincronizador de esquema, Hangfire y el usuario del MVP.
    /// </summary>
    public static IHostApplicationBuilder AddDotFoundryPlatform(this IHostApplicationBuilder builder, Action<PlatformOptions> configure)
    {
        var options = new PlatformOptions { TimeZone = builder.Configuration["DotFoundry:TimeZone"] };
        // Retención de la papelera y de las copias, y conexiones por entorno (03/12/2026): ajustes del operador de la instancia.
        if (int.TryParse(builder.Configuration["DotFoundry:SnapshotRetentionDays"], out var retention) && retention > 0)
            options.SnapshotRetentionDays = retention;
        if (int.TryParse(builder.Configuration["DotFoundry:EnvironmentMaxPoolSize"], out var pool) && pool > 0)
            options.EnvironmentMaxPoolSize = pool;
        if (TimeSpan.TryParse(builder.Configuration["DotFoundry:Data:LockTimeout"], System.Globalization.CultureInfo.InvariantCulture, out var lockTimeout) && lockTimeout > TimeSpan.Zero)
            options.LockTimeout = lockTimeout;
        if (TimeSpan.TryParse(builder.Configuration["DotFoundry:Dialogs:Timeout"], System.Globalization.CultureInfo.InvariantCulture, out var dialogTimeout) && dialogTimeout > TimeSpan.Zero)
            options.DialogTimeout = dialogTimeout;
        configure(options);
        var services = builder.Services;
        services.AddSingleton(options);

        var connectionString = builder.Configuration.GetConnectionString(options.ConnectionStringName)
            ?? throw new InvalidOperationException($"Connection string '{options.ConnectionStringName}' is missing.");

        // Un modelo por entorno: el registro lo compila al cargar cada entorno (el de arranque con las extensiones del host;
        // los paquetes instalados se cargan después de sincronizar el esquema, porque están en la base de datos del entorno).
        services.AddSingleton(provider => new EnvironmentRegistry(options, connectionString, provider.GetRequiredService<IServiceScopeFactory>(), provider.GetRequiredService<ILoggerFactory>()));
        services.AddSingleton<EnvironmentProvisioner>();
        services.AddSingleton<EnvironmentSnapshots>();
        services.AddSingleton<ExtensionValidator>();
        services.AddScoped<EnvironmentAccessor>();
        services.AddScoped<ITenantContext>(provider => provider.GetRequiredService<EnvironmentAccessor>());
        services.AddScoped<ICompanyContext>(provider => provider.GetRequiredService<EnvironmentAccessor>());
        services.AddScoped<IMetadataModelProvider>(provider => provider.GetRequiredService<EnvironmentAccessor>().Current.Models);
        services.AddScoped(provider => provider.GetRequiredService<EnvironmentAccessor>().Current.Catalog);
        services.AddScoped<IDbContextFactory<PlatformDbContext>, EnvironmentDbContextFactory>();
        services.AddScoped<ExtensionValidationJob>();
        services.AddScoped<ExtensionPackageService>();
        services.AddScoped<EnvironmentJobs>();
        services.AddScoped<ControlPlaneService>();
        // Miembros de las organizaciones (26/11/2026): la pertenencia y el centro de administración los leen en memoria.
        services.AddSingleton<OrganizationMembers>();
        services.AddScoped<CompanyService>();
        services.AddScoped<CompanyCopier>();
        services.AddTransient<CompanyJobs>();
        services.AddScoped<UserTimeZone>();

        services.TryAddSingleton(TimeProvider.System);
        // Cifra los campos [Secret] (03/12/2026); la seguridad fija dónde se guardan las claves (DOTFOUNDRY_KEYS_PATH).
        services.AddDataProtection();
        services.TryAddScoped<ICurrentUser, DevelopmentUser>();
        services.TryAddScoped<IAdminCenterAccess, AllowAllAdminCenterAccess>();
        services.AddScoped<EntityHooksInterceptor>();
        // Fase 3: eventos entre extensiones, servicios de extensión, jobs declarados e instalación/upgrade.
        services.AddScoped<EventDispatcher>();
        services.AddScoped<IEntityEventDispatcher>(provider => provider.GetRequiredService<EventDispatcher>());
        services.AddScoped<IEventPublisher>(provider => provider.GetRequiredService<EventDispatcher>());
        services.AddScoped<IJobScheduler, HangfireJobScheduler>();
        services.AddScoped<ExtensionJobRunner>();
        services.AddSingleton<ExtensionLifecycleRunner>();
        services.TryAddSingleton<IPermissionSetSync, NoPermissionSetSync>();
        services.AddScoped<SchemaSynchronizer>(provider => new SchemaSynchronizer(
            provider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContext(), provider.GetRequiredService<ILogger<SchemaSynchronizer>>()));
        services.AddScoped<TableSources>();
        // Las pantallas de la plataforma son páginas normales sobre estas tablas (15/10/2026): sus orígenes llevan a los servicios.
        services.AddTableSource<ExtensionPackage, Platform.ExtensionPackageSource>();
        // Galerías de extensiones (03/12/2026): feeds NuGet del plano de control y la galería de cada entorno.
        var feeds = new Extensions.Gallery.PackageFeedOptions { AllowHttp = builder.Environment.IsDevelopment() };
        builder.Configuration.GetSection(Extensions.Gallery.PackageFeedOptions.Section).Bind(feeds);
        services.AddDotFoundryExtensionGallery(feeds);
        services.AddTableSource<Company, Platform.CompanySource>();
        services.AddTableSource<Platform.PlatformCustomer, Platform.PlatformCustomerSource>();
        services.AddTableSource<Platform.PlatformEnvironment, Platform.PlatformEnvironmentSource>();
        services.AddTableSource<Platform.PlatformTimeZone, Platform.PlatformTimeZoneSource>();
        services.AddTableSource<JobQueue.JobDefinition, JobQueue.JobDefinitionSource>();
        services.AddTableSource<Platform.PlatformJobQueueEntry, Platform.PlatformBackgroundJobSource>();
        // Metadatos consultables (punto 5.4): tablas, campos y páginas del modelo del entorno.
        services.AddScoped<Platform.MetadataInformationService>();
        services.AddTableSource<Platform.TableInformation, Platform.TableInformationSource>();
        services.AddTableSource<Platform.FieldInformation, Platform.FieldInformationSource>();
        services.AddTableSource<Platform.PageInformation, Platform.PageInformationSource>();
        services.AddScoped<TableService>();
        // Acciones de página: el autorizador es el enganche del sistema de permisos; sin él, todo permitido.
        services.TryAddScoped<IPageActionAuthorizer, AllowAllActions>();
        services.AddScoped<PageActionRunner>();
        services.AddSingleton<ActionDownloads>();
        services.AddScoped<Api.ApiService>();
        // /health: la base de datos y los entornos (03/12/2026); /alive sigue sin tocar nada.
        services.AddHealthChecks().AddCheck<PlatformHealthCheck>("platform", tags: ["ready"]);
        Api.ApiEndpoints.AddDotFoundryApiRateLimit(services, builder.Configuration);
        // Webhooks de la API (13/11/2026): DotFoundry:Api:Webhooks; http:// solo en desarrollo salvo que se diga otra cosa.
        var webhooks = new Api.Webhooks.WebhookOptions { AllowHttp = builder.Environment.IsDevelopment() };
        builder.Configuration.GetSection(Api.Webhooks.WebhookOptions.Section).Bind(webhooks);
        var outbound = new Http.OutboundOptions();
        builder.Configuration.GetSection(Http.OutboundOptions.Section).Bind(outbound);
        Http.OutboundHttpServiceCollectionExtensions.AddDotFoundryOutboundHttp(services, outbound);
        services.AddDotFoundryWebhooks(webhooks, dispatch: options.RunJobServer);
        // Correo saliente (03/12/2026): buzones del entorno y bandeja de salida enviada en segundo plano (DotFoundry:Email).
        var email = new Email.EmailOptions();
        builder.Configuration.GetSection(Email.EmailOptions.Section).Bind(email);
        Email.EmailServiceCollectionExtensions.AddDotFoundryEmail(services, email, dispatch: options.RunJobServer);
        // Cola de trabajos (03/12/2026): las entradas del entorno mandan y el despachador encola en Hangfire (DotFoundry:JobQueue).
        var jobQueue = new JobQueue.JobQueueOptions();
        builder.Configuration.GetSection(JobQueue.JobQueueOptions.Section).Bind(jobQueue);
        JobQueue.JobQueueServiceCollectionExtensions.AddDotFoundryJobQueue(services, jobQueue, dispatch: options.RunJobServer);
        services.AddScoped<Pages.PageRecordsRunner>();
        // Preguntas al usuario y triggers de página (03/12/2026): el presentador de la interfaz (sin circuito, nadie contesta),
        // el estado de las páginas abiertas y quien ejecuta los triggers.
        services.AddScoped<Dialogs.DialogPresenter>();
        services.AddScoped<Pages.PageStateStore>();
        services.AddScoped<Pages.PageTriggerRunner>();
        services.AddScoped<Pages.WizardRunner>();
        services.AddScoped<Pages.WorksheetService>();
        services.AddScoped<Extensibility.ComputedFieldsRunner>();
        // Inicio (Role Centers): perfiles, disposición por usuario y datos de los widgets.
        services.AddScoped<RoleCenters.RoleCenterService>();
        services.AddScoped<Personalization.PersonalizationService>();
        services.AddScoped<Personalization.PageBookmarkService>();
        services.AddScoped<Diagrams.DiagramService>();
        // Calendario, kanban y Gantt (punto 5).
        services.AddScoped<Planning.PlanningService>();
        // Archivos (15/10/2026): un almacén para todos los entornos (disco local o S3) y los archivos de la sesión.
        var storage = new Storage.StorageOptions();
        builder.Configuration.GetSection(Storage.StorageOptions.Section).Bind(storage);
        services.AddSingleton(storage);
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<Storage.IBlobStore>(services, _ => storage.Provider == Storage.StorageProvider.S3
            ? new Storage.S3BlobStore(storage.S3)
            : new Storage.LocalDiskBlobStore(storage.LocalPath));
        services.AddScoped(provider => new Storage.FileStorage(provider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(), provider.GetRequiredService<Storage.IBlobStore>(),
            storage, provider.GetRequiredService<EnvironmentAccessor>().Current.DatabaseName, provider.GetService<IPermissions>(), provider.GetService<ICurrentUser>()));
        services.AddScoped<Files.IFileStorage>(provider => provider.GetRequiredService<Storage.FileStorage>());
        services.AddSingleton<Storage.StorageCleanup>();
        // Registro de cambios (20/11/2026): siempre activo, escrito en segundo plano en otra transacción.
        services.AddDotFoundryChangeLog(runWriter: true);
        services.AddScoped<RoleCenters.WidgetDataService>();
        // Informes (13/11/2026): los motores de PDF y Excel los añade AddDotFoundryReporting (DotFoundry.Reporting).
        services.TryAddSingleton(new Reports.ReportLimits());
        services.AddScoped<Reports.ReportRunner>();
        services.AddScoped<DotFoundry.Reports.IReportRunner>(provider => provider.GetRequiredService<Reports.ReportRunner>());
        services.AddScoped<Reports.ReportJobs>();
        // Excel en las listas (20/11/2026): el motor (IExcelWorkbook) también lo añade AddDotFoundryReporting.
        services.TryAddSingleton(new Excel.ExcelLimits());
        services.AddScoped<Excel.ExcelListService>();
        services.AddScoped<Files.IExcelExport, Excel.ExcelExport>();
        // Licencias (24/11/2026): el estado de licencias de cada entorno lo da un ILicenseChecker (el Hub, DotFoundry.Hub); sin
        // él todo vale como gratis y el latido no hace nada.
        var licensing = new Licensing.LicensingOptions();
        builder.Configuration.GetSection(Licensing.LicensingOptions.Section).Bind(licensing);
        services.AddSingleton(licensing);
        services.AddSingleton<Licensing.LicensingState>();
        services.AddSingleton<Licensing.LicenseHeartbeat>();
        services.AddScoped<Licensing.LicenseJobs>();
        services.TryAddScoped<Licensing.ISeatLicenses, Licensing.AllSeats>();
        services.TryAddSingleton<Licensing.IEnvironmentMembership, Licensing.OpenMembership>();
        services.AddScoped<DotFoundry.Licensing.IEntitlements, Licensing.Entitlements>();
        services.AddTableSource<Platform.ExtensionLicenseEntry, Platform.ExtensionLicenseSource>();
        services.TryAddScoped<DotFoundry.Licensing.IUsageEvents, Licensing.LoggedUsageEvents>();
        services.AddScoped<Security.ScopeIdentity>();
        services.TryAddScoped<Security.IUserImpersonation, Security.NoUserImpersonation>();

        // Hangfire guarda sus colas en el plano de control; cada job recibe el entorno sobre el que trabaja.
        services.AddHangfire(hangfire => hangfire
            .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
            .UseSimpleAssemblyNameTypeSerializer()
            .UseRecommendedSerializerSettings()
            .UsePostgreSqlStorage(storage => storage.UseNpgsqlConnection(connectionString), new PostgreSqlStorageOptions { SchemaName = "hangfire", PrepareSchemaIfNecessary = true }));
        if (options.RunJobServer)
            services.AddHangfireServer(server => server.Queues = ["default", ExtensionValidationJob.Queue, EnvironmentJobs.Queue, ExtensionJobRunner.Queue, Reports.ReportJobs.Queue]);

        if (options.SynchronizeSchemaOnStartup)
            services.AddHostedService<EnvironmentsOnStartup>();

        return builder;
    }

    private static void TryAddSingleton<T>(this IServiceCollection services, T instance) where T : class =>
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton(services, instance);

    private static void TryAddScoped<TService, TImplementation>(this IServiceCollection services) where TService : class where TImplementation : class, TService =>
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<TService, TImplementation>(services);

    private static void TryAddSingleton<TService, TImplementation>(this IServiceCollection services) where TService : class where TImplementation : class, TService =>
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<TService, TImplementation>(services);
}

/// <summary>
/// Al arrancar: sincroniza el plano de control, carga los entornos activos (cada uno sincroniza su esquema y carga sus
/// paquetes instalados) y, si no hay ninguno, crea el cliente y el entorno de producción por defecto con su primera
/// empresa. Un cambio destructivo detiene el arranque con el detalle.
/// </summary>
internal sealed class EnvironmentsOnStartup(EnvironmentRegistry registry, EnvironmentProvisioner provisioner, IServiceProvider services) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await registry.StartAsync(cancellationToken);
        await provisioner.EnsureDefaultEnvironmentAsync(cancellationToken);
        // Limpieza diaria del almacenamiento de archivos de todos los entornos, de madrugada (UTC).
        services.GetService<IRecurringJobManager>()?.AddOrUpdate<Storage.StorageCleanup>(Storage.StorageCleanup.RecurringJobId, "default",
            cleanup => cleanup.RunAsync(CancellationToken.None), Cron.Daily(3), new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
        // Papelera de entornos y copias de producción: se eliminan pasados los días de retención.
        services.GetService<IRecurringJobManager>()?.AddOrUpdate<EnvironmentSnapshots>(EnvironmentSnapshots.RecurringJobId, EnvironmentJobs.Queue,
            snapshots => snapshots.PurgeAsync(CancellationToken.None), Cron.Daily(4), new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
        // Retención del registro de cambios, también de madrugada.
        services.GetService<IRecurringJobManager>()?.AddOrUpdate<ChangeLog.ChangeLogRetention>(ChangeLog.ChangeLogRetention.RecurringJobId, "default",
            retention => retention.RunAsync(CancellationToken.None), Cron.Daily(2), new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
        // Limpieza de la bandeja de salida del correo: enviados y cancelados más antiguos que la retención.
        services.GetService<IRecurringJobManager>()?.AddOrUpdate<Email.EmailRetention>(Email.EmailRetention.RecurringJobId, "default",
            retention => retention.RunAsync(CancellationToken.None), Cron.Daily(2), new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
        // Registro de la cola de trabajos: se borran las ejecuciones más antiguas que la retención. Y fuera los recurrentes de
        // Hangfire que registraba cada [Job(Cron)] antes de la cola (03/12/2026).
        services.GetService<IRecurringJobManager>()?.AddOrUpdate<JobQueue.JobQueueLogRetention>(JobQueue.JobQueueLogRetention.RecurringJobId, "default",
            retention => retention.RunAsync(CancellationToken.None), Cron.Daily(2), new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
        Extensibility.LegacyRecurringJobs.Remove(services);
        // Comprobación diaria de licencias y, después, borrado de los entornos cuyo periodo de gracia pasó.
        var licensing = services.GetRequiredService<Licensing.LicensingOptions>();
        services.GetService<IRecurringJobManager>()?.AddOrUpdate<Licensing.LicenseHeartbeat>(Licensing.LicenseHeartbeat.RecurringJobId, EnvironmentJobs.Queue,
            heartbeat => heartbeat.CheckAllAsync(CancellationToken.None), Cron.Daily(licensing.CheckHourUtc), new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
        services.GetService<IRecurringJobManager>()?.AddOrUpdate<Licensing.LicenseHeartbeat>(Licensing.LicenseHeartbeat.GraceJobId, EnvironmentJobs.Queue,
            heartbeat => heartbeat.SweepGraceAsync(CancellationToken.None), Cron.Daily((licensing.CheckHourUtc + 1) % 24), new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
        // Actualizaciones de las extensiones instaladas, en las galerías de cada entorno.
        services.GetService<IRecurringJobManager>()?.AddOrUpdate<Extensions.Gallery.GalleryUpdateJob>(Extensions.Gallery.GalleryUpdateJob.RecurringJobId, "default",
            job => job.CheckAllAsync(CancellationToken.None), Cron.Daily(Math.Clamp(services.GetRequiredService<Extensions.Gallery.PackageFeedOptions>().UpdateCheckHourUtc, 0, 23)),
            new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
