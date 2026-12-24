using Hangfire;
using Hangfire.PostgreSql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using DotFoundry.Data;
using DotFoundry.Extensions;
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
    /// Registers the platform: the environment registry (the control plane in the configured database and one database
    /// per customer environment), the scoped session (environment and company), the session environment's
    /// <see cref="PlatformDbContext"/> with the hooks interceptor, the schema synchronizer, Hangfire and the development user.
    /// </summary>
    public static IHostApplicationBuilder AddDotFoundryPlatform(this IHostApplicationBuilder builder, Action<PlatformOptions> configure)
    {
        var configuration = builder.Configuration;
        var hosting = configuration.Read(Hosting.HostingOptions.Section, new Hosting.HostingOptions());
        var options = ReadOptions(configuration, hosting);
        configure(options);
        var services = builder.Services;
        services.AddSingleton(options);
        services.AddSingleton(hosting);
        var connectionString = UseApplicationRole(configuration, options, hosting);

        AddEnvironments(services, configuration, options, connectionString);
        AddExtensibility(services);
        AddExtensionDistribution(services, configuration, builder.Environment);
        AddSystemPages(services, configuration);
        AddPageActions(services);
        AddApi(services, configuration, builder.Environment, options);
        AddBackgroundQueues(services, configuration, options);
        AddPageServices(services);
        AddFiles(services, configuration, options);
        AddTelemetry(services, configuration);
        AddInstanceEmail(services);
        AddReportsAndChangeLog(services);
        AddOrganizations(services, configuration);
        AddContainers(services, hosting);
        AddHangfire(services, options, hosting, connectionString);
        AddStartup(services, options, hosting);

        return builder;
    }

    private static PlatformOptions ReadOptions(IConfiguration configuration, Hosting.HostingOptions hosting)
    {
        var options = new PlatformOptions { TimeZone = configuration["DotFoundry:TimeZone"] };
        // Instance operator settings: backup retention and connections per environment.
        if (int.TryParse(configuration["DotFoundry:SnapshotRetentionDays"], out var retention) && retention > 0)
            options.SnapshotRetentionDays = retention;
        if (int.TryParse(configuration["DotFoundry:EnvironmentMaxPoolSize"], out var pool) && pool > 0)
            options.EnvironmentMaxPoolSize = pool;
        if (TimeSpan.TryParse(configuration["DotFoundry:Data:LockTimeout"], System.Globalization.CultureInfo.InvariantCulture, out var lockTimeout) && lockTimeout > TimeSpan.Zero)
            options.LockTimeout = lockTimeout;
        if (int.TryParse(configuration["DotFoundry:JobQueue:TransientRetries"], out var retries) && retries >= 0)
            options.JobTransientRetries = retries;
        if (int.TryParse(configuration["DotFoundry:Api:IdempotencyHours"], out var idempotency) && idempotency > 0)
            options.IdempotencyHours = idempotency;
        if (TimeSpan.TryParse(configuration["DotFoundry:Dialogs:Timeout"], System.Globalization.CultureInfo.InvariantCulture, out var dialogTimeout) && dialogTimeout > TimeSpan.Zero)
            options.DialogTimeout = dialogTimeout;
        if (int.TryParse(configuration["DotFoundry:Notifications:RetentionDays"], out var notificationDays) && notificationDays >= 0)
            options.NotificationRetentionDays = notificationDays;
        // Container per environment: a process started with DotFoundry:Hosting:Environment serves only that environment.
        options.WorkerEnvironment = hosting.IsWorker ? hosting.Environment!.Trim() : null;
        return options;
    }

    /// <summary>The control plane connection string, with the platform's own role.</summary>
    private static string UseApplicationRole(IConfiguration configuration, PlatformOptions options, Hosting.HostingOptions hosting)
    {
        var connectionString = configuration.GetConnectionString(options.ConnectionStringName)
            ?? throw new InvalidOperationException($"Connection string '{options.ConnectionStringName}' is missing.");
        // A superuser would bypass the environment roles: before anything else connects (security and Hangfire read the same
        // connection string later), the platform moves to its own role without superuser rights.
        try
        {
            if (new EnvironmentDatabaseRoles(connectionString).ApplicationRoleAsync(options.EnvironmentDatabasePrefix, CancellationToken.None).GetAwaiter().GetResult() is { } application)
            {
                connectionString = application;
                configuration[$"ConnectionStrings:{options.ConnectionStringName}"] = application;
            }
            hosting.WorkerConnectionString = (options.ConnectionStringName, connectionString);
        }
        catch (NpgsqlException ex)
        {
            options.ApplicationRoleFailure = ex.Message;
        }
        return connectionString;
    }

    private static void AddEnvironments(IServiceCollection services, IConfiguration configuration, PlatformOptions options, string connectionString)
    {
        // One model per environment, compiled by the registry when it loads each environment (the startup one with the
        // host's extensions; installed packages load after the schema sync because they live in the environment database).
        services.AddSingleton(provider => new EnvironmentRegistry(options, connectionString, provider.GetRequiredService<IServiceScopeFactory>(), provider.GetRequiredService<ILoggerFactory>()));
        services.AddSingleton<EnvironmentProvisioner>();
        services.AddSingleton<EnvironmentSnapshots>();
        services.AddDotFoundryExtensionPolicy(configuration);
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
        // Organization members: membership checks and the admin center read them from memory.
        services.AddSingleton<OrganizationMembers>();
        Branding.BrandingServiceCollectionExtensions.AddDotFoundryBranding(services);
        services.AddScoped<CompanyService>();
        services.AddScoped<CompanyCopier>();
        services.AddTransient<CompanyJobs>();
        services.AddScoped<UserTimeZone>();
    }

    private static void AddExtensibility(IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        // Encrypts [Secret] fields; security sets where the keys are stored (DOTFOUNDRY_KEYS_PATH).
        services.AddDataProtection();
        services.TryAddScoped<ICurrentUser, DevelopmentUser>();
        services.TryAddScoped<IAdminCenterAccess, AllowAllAdminCenterAccess>();
        services.AddScoped<EntityHooksInterceptor>();
        // Events between extensions, extension services, declared jobs and install/upgrade.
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
    }

    private static void AddExtensionDistribution(IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        // The platform screens are regular pages over these tables; their sources call the services.
        services.AddTableSource<ExtensionPackage, Platform.ExtensionPackageSource>();
        // Extension galleries: the control plane's NuGet feeds and each environment's gallery.
        var feeds = configuration.Read(Extensions.Gallery.PackageFeedOptions.Section, new Extensions.Gallery.PackageFeedOptions { AllowHttp = environment.IsDevelopment() });
        services.AddDotFoundryExtensionGallery(feeds);
        // Each environment's symbol feed: what is installed there, for developers to restore and debug against.
        var symbolFeed = configuration.Read(Extensions.Symbols.SymbolFeedOptions.Section, new Extensions.Symbols.SymbolFeedOptions());
        services.AddSingleton(symbolFeed);
        services.AddScoped<Extensions.Symbols.SymbolFeed>();
        services.AddTableSource<Platform.SymbolPackage, Platform.SymbolPackageSource>();
        // Publishing from the developer's machine to a sandbox with a developer token (dotnet dotfoundry publish).
        var developerPublish = configuration.Read(Extensions.Development.DeveloperPublishOptions.Section, new Extensions.Development.DeveloperPublishOptions());
        services.AddSingleton(developerPublish);
        services.AddSingleton<Extensions.Development.DeveloperProof>();
        services.AddSingleton<Extensions.Development.DeveloperTokens>();
        services.AddSingleton<IEnvironmentLifecycleEvents, Extensions.Development.DeveloperTokenLifecycle>();
        services.AddTableSource<Platform.PlatformDeveloperToken, Platform.PlatformDeveloperTokenSource>();
    }

    private static void AddSystemPages(IServiceCollection services, IConfiguration configuration)
    {
        // Session debugging: which session each execution comes from, the open debug sessions and their pages.
        var debugging = configuration.Read(Debugging.DebuggingOptions.Section, new Debugging.DebuggingOptions());
        Debugging.DebuggingServiceCollectionExtensions.AddDotFoundryDebugging(services, debugging);
        services.AddTableSource<Company, Platform.CompanySource>();
        services.AddTableSource<Platform.PlatformCustomer, Platform.PlatformCustomerSource>();
        services.AddTableSource<Platform.PlatformEnvironment, Platform.PlatformEnvironmentSource>();
        services.AddTableSource<Platform.PlatformTimeZone, Platform.PlatformTimeZoneSource>();
        services.AddTableSource<JobQueue.JobDefinition, JobQueue.JobDefinitionSource>();
        services.AddTableSource<Platform.PlatformJobQueueEntry, Platform.PlatformBackgroundJobSource>();
        // Queryable metadata: the environment model's tables, fields and pages.
        services.AddScoped<Platform.MetadataInformationService>();
        services.AddTableSource<DotFoundry.Metadata.TableInformation, Platform.TableInformationSource>();
        services.AddTableSource<DotFoundry.Metadata.FieldInformation, Platform.MetadataTableSource<DotFoundry.Metadata.FieldInformation>>();
        services.AddTableSource<DotFoundry.Metadata.PageInformation, Platform.MetadataTableSource<DotFoundry.Metadata.PageInformation>>();
        services.AddTableSource<DotFoundry.Metadata.PageActionInformation, Platform.MetadataTableSource<DotFoundry.Metadata.PageActionInformation>>();
        services.AddTableSource<DotFoundry.Metadata.EnumInformation, Platform.MetadataTableSource<DotFoundry.Metadata.EnumInformation>>();
        services.AddTableSource<DotFoundry.Metadata.EnumValueInformation, Platform.MetadataTableSource<DotFoundry.Metadata.EnumValueInformation>>();
        services.AddTableSource<DotFoundry.Metadata.ReportInformation, Platform.MetadataTableSource<DotFoundry.Metadata.ReportInformation>>();
        services.AddTableSource<DotFoundry.Metadata.QueryInformation, Platform.MetadataTableSource<DotFoundry.Metadata.QueryInformation>>();
        services.AddTableSource<DotFoundry.Metadata.PermissionSetInformation, Platform.MetadataTableSource<DotFoundry.Metadata.PermissionSetInformation>>();
        services.AddTableSource<DotFoundry.Metadata.PermissionInformation, Platform.MetadataTableSource<DotFoundry.Metadata.PermissionInformation>>();
        services.AddTableSource<DotFoundry.Metadata.ExtensionInformation, Platform.MetadataTableSource<DotFoundry.Metadata.ExtensionInformation>>();
    }

    private static void AddPageActions(IServiceCollection services)
    {
        services.AddScoped<TableService>();
        // Page actions: the authorizer is the permission system's hook; without it, everything is allowed.
        services.TryAddScoped<IPageActionAuthorizer, AllowAllActions>();
        services.AddScoped<PageActionRunner>();
        services.AddScoped<ErrorFixRunner>();
        // Notifications: the inbox signals are per process; the shell reads and marks the inbox through NotificationInbox.
        services.AddSingleton<Notifications.NotificationSignals>();
        services.AddScoped<Notifications.NotificationInbox>();
        services.AddScoped<Notifications.NotificationActionRunner>();
        services.AddSingleton<Notifications.NotificationRetention>();
        services.AddSingleton<ActionDownloads>();
        services.AddScoped<Api.ApiService>();
    }

    private static void AddApi(IServiceCollection services, IConfiguration configuration, IHostEnvironment environment, PlatformOptions options)
    {
        // /health checks the database and the environments; /alive touches nothing.
        services.AddHealthChecks().AddCheck<PlatformHealthCheck>("platform", tags: ["ready"]);
        Api.ApiEndpoints.AddDotFoundryApiRateLimit(services, configuration);
        // The MCP server of each environment: its API pages as tools for agents.
        Mcp.McpEndpoints.AddDotFoundryMcp(services);
        // API webhooks (DotFoundry:Api:Webhooks); http:// only in development unless configured otherwise.
        var webhooks = configuration.Read(Api.Webhooks.WebhookOptions.Section, new Api.Webhooks.WebhookOptions { AllowHttp = environment.IsDevelopment() });
        var outbound = configuration.Read(Http.OutboundOptions.Section, new Http.OutboundOptions());
        Http.OutboundHttpServiceCollectionExtensions.AddDotFoundryOutboundHttp(services, outbound);
        services.AddDotFoundryWebhooks(webhooks, dispatch: options.RunJobServer);
    }

    private static void AddBackgroundQueues(IServiceCollection services, IConfiguration configuration, PlatformOptions options)
    {
        // Outgoing email: environment mailboxes and an outbox sent in the background (DotFoundry:Email).
        var email = configuration.Read(Email.EmailOptions.Section, new Email.EmailOptions());
        Email.EmailServiceCollectionExtensions.AddDotFoundryEmail(services, email, dispatch: options.RunJobServer);
        // Job queue: the environment's entries are the source of truth and the dispatcher enqueues in Hangfire (DotFoundry:JobQueue).
        var jobQueue = configuration.Read(JobQueue.JobQueueOptions.Section, new JobQueue.JobQueueOptions());
        JobQueue.JobQueueServiceCollectionExtensions.AddDotFoundryJobQueue(services, jobQueue, dispatch: options.RunJobServer);
    }

    private static void AddPageServices(IServiceCollection services)
    {
        services.AddScoped<Pages.PageRecordsRunner>();
        // User dialogs and page triggers: the UI presenter (without a circuit nobody answers), the state of open pages
        // and the trigger runner.
        services.AddScoped<Dialogs.DialogPresenter>();
        services.AddScoped<Pages.PageStateStore>();
        services.AddScoped<Pages.PageTriggerRunner>();
        services.AddScoped<Pages.WizardRunner>();
        services.AddScoped<Pages.WorksheetService>();
        services.AddScoped<Extensibility.ComputedFieldsRunner>();
        // Role Centers: profiles, per-user layout and widget data.
        services.AddScoped<RoleCenters.RoleCenterService>();
        services.AddTableSource<RoleCenters.RoleCenterPage, RoleCenters.RoleCenterPageSource>();
        services.AddScoped<Platform.EnvironmentUsers>();
        services.AddScoped<Personalization.PersonalizationService>();
        services.AddScoped<Personalization.PageBookmarkService>();
        services.AddScoped<Diagrams.DiagramService>();
        services.AddScoped<Planning.PlanningService>();
    }

    private static void AddFiles(IServiceCollection services, IConfiguration configuration, PlatformOptions options)
    {
        // Files: the platform's store and settings (Admin center, Files), the stores of extensions, each environment's
        // choice and the migrations between them. The Storage section is deprecated: it only seeds the settings once.
        var storage = configuration.Read(Storage.StorageOptions.Section, new Storage.StorageOptions());
        services.AddSingleton(storage);
        services.AddSingleton<Storage.FileStorageSettingsService>();
        services.AddSingleton<Storage.FileStores>();
        services.AddSingleton<Storage.FileMigrationRunner>();
        if (options.RunJobServer)
            services.AddHostedService(provider => provider.GetRequiredService<Storage.FileMigrationRunner>());
        services.AddSingleton<Storage.FileMigrations>();
        services.AddSingleton<Http.PrivateNetworkRules>();
        services.AddTableSource<Platform.PlatformFileSettings, Platform.PlatformFileSettingsSource>();
        services.AddTableSource<Platform.PlatformFileStoreEntry, Platform.PlatformFileStoreSource>();
        services.AddTableSource<Platform.PlatformFileStoreSetting, Platform.PlatformFileStoreSettingSource>();
        services.AddTableSource<Platform.PlatformFileStoreOption, Platform.PlatformFileStoreOptionSource>();
        services.AddTableSource<Platform.PlatformPrivateNetworkEntry, Platform.PlatformPrivateNetworkSource>();
        services.AddScoped(provider => Storage.EnvironmentFileStores.For(provider.GetRequiredService<Storage.FileStores>(), provider.GetRequiredService<EnvironmentAccessor>().Current));
        services.AddScoped(provider => new Storage.FileStorage(provider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(), provider.GetRequiredService<Storage.EnvironmentFileStores>(),
            provider.GetService<IPermissions>(), provider.GetService<ICurrentUser>()));
        services.AddScoped<Files.IFileStorage>(provider => provider.GetRequiredService<Storage.FileStorage>());
        services.AddSingleton<Storage.StorageCleanup>();
    }

    private static void AddTelemetry(IServiceCollection services, IConfiguration configuration)
    {
        // Extension telemetry: events to the instance's OpenTelemetry pipeline and, where staff allow it, to publishers.
        var telemetry = configuration.Read(Telemetry.TelemetryOptions.Section, new Telemetry.TelemetryOptions());
        services.AddSingleton(telemetry);
        services.AddSingleton<Telemetry.ExtensionTelemetrySettings>();
        services.AddSingleton<Telemetry.ITelemetryPublisherSink, Telemetry.OtlpPublisherSink>();
        services.AddSingleton<Telemetry.ExtensionTelemetry>();
        services.AddTableSource<Platform.PlatformExtensionTelemetry, Platform.PlatformExtensionTelemetrySource>();
        services.AddTableSource<Platform.PlatformSentTelemetryEvent, Platform.PlatformSentTelemetryEventSource>();
    }

    private static void AddInstanceEmail(IServiceCollection services)
    {
        // The instance's own email (Admin center): account, templates and outbox in the control plane.
        services.AddSingleton<Email.SystemEmailService>();
        services.AddTableSource<Platform.PlatformInstanceEmail, Platform.PlatformInstanceEmailSource>();
        services.AddTableSource<Platform.PlatformSystemEmailTemplate, Platform.PlatformSystemEmailTemplateSource>();
        services.AddTableSource<Platform.PlatformInstanceEmailOutboxEntry, Platform.PlatformInstanceEmailOutboxSource>();
    }

    private static void AddReportsAndChangeLog(IServiceCollection services)
    {
        // Change log: always on, written in the background in a separate transaction.
        services.AddDotFoundryChangeLog(runWriter: true);
        services.AddScoped<RoleCenters.WidgetDataService>();
        // Reports: AddDotFoundryReporting (DotFoundry.Reporting) adds the PDF and Excel engines.
        services.TryAddSingleton(new Reports.ReportLimits());
        services.AddScoped<Reports.ReportRunner>();
        services.AddScoped<DotFoundry.Reports.IReportRunner>(provider => provider.GetRequiredService<Reports.ReportRunner>());
        services.AddScoped<Reports.ReportJobs>();
        // Excel export from lists: AddDotFoundryReporting also adds the engine (IExcelWorkbook).
        services.TryAddSingleton(new Excel.ExcelLimits());
        services.AddScoped<Excel.ExcelListService>();
        services.AddScoped<Files.IExcelExport, Excel.ExcelExport>();
    }

    private static void AddOrganizations(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Environments.CustomerDirectory>();
        services.TryAddSingleton<Environments.IEnvironmentMembership, Environments.OpenMembership>();
        services.AddScoped<Security.ScopeIdentity>();
        services.TryAddScoped<Security.IUserImpersonation, Security.NoUserImpersonation>();

        // Organization quotas (DotFoundry:Quotas), off by default. The state also holds the environment tiers.
        var quotas = configuration.Read(Quotas.QuotaOptions.Section, new Quotas.QuotaOptions());
        services.AddSingleton(quotas);
        services.AddSingleton<Quotas.QuotaState>();
        services.AddScoped<Quotas.QuotaService>();
        services.AddTableSource<Platform.PlatformQuotaPlan, Platform.PlatformQuotaPlanSource>();
        services.AddTableSource<Platform.PlatformEnvironmentTier, Platform.PlatformEnvironmentTierSource>();
    }

    private static void AddContainers(IServiceCollection services, Hosting.HostingOptions hosting)
    {
        // The main instance starts, routes to and stops the containers of the environments that run in one.
        if (!hosting.CanStartContainers) return;
        services.AddHttpClient(nameof(Hosting.ContainerEnvironments));
        services.AddSingleton<Hosting.IEnvironmentContainers>(provider => hosting.Provider switch
        {
            Hosting.ContainerProvider.Docker => ActivatorUtilities.CreateInstance<Hosting.DockerEnvironmentContainers>(provider),
            _ => throw new InvalidOperationException($"Unknown container provider {hosting.Provider}."),
        });
        services.AddSingleton<Hosting.ContainerEnvironments>();
    }

    private static void AddHangfire(IServiceCollection services, PlatformOptions options, Hosting.HostingOptions hosting, string connectionString)
    {
        // Hangfire keeps its queues in the control plane and each job receives the environment it works on. An environment's
        // container keeps them in its own database and does not run the provisioning queue, which belongs to the main instance.
        var jobStorage = connectionString;
        if (hosting.IsWorker)
        {
            if (string.IsNullOrWhiteSpace(hosting.Database))
                throw new InvalidOperationException($"DotFoundry:Hosting:Database is required with DotFoundry:Hosting:Environment. ({Hosting.HostingErrors.WorkerConfiguration})");
            jobStorage = new Npgsql.NpgsqlConnectionStringBuilder(connectionString) { Database = hosting.Database.Trim() }.ConnectionString;
        }
        services.AddHangfire(hangfire => hangfire
            .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
            .UseSimpleAssemblyNameTypeSerializer()
            .UseRecommendedSerializerSettings()
            .UsePostgreSqlStorage(storage => storage.UseNpgsqlConnection(jobStorage), new PostgreSqlStorageOptions { SchemaName = "hangfire", PrepareSchemaIfNecessary = true }));
        if (options.RunJobServer)
            services.AddHangfireServer(server =>
            {
                server.Queues = hosting.IsWorker
                    ? ["default", ExtensionValidationJob.Queue, ExtensionJobRunner.Queue, Reports.ReportJobs.Queue]
                    : ["default", ExtensionValidationJob.Queue, EnvironmentJobs.Queue, ExtensionJobRunner.Queue, Reports.ReportJobs.Queue];
                if (hosting.ParallelJobs > 0)
                    server.WorkerCount = hosting.ParallelJobs;
            });
    }

    private static void AddStartup(IServiceCollection services, PlatformOptions options, Hosting.HostingOptions hosting)
    {
        if (!options.SynchronizeSchemaOnStartup) return;
        services.AddHostedService<EnvironmentsOnStartup>();
        services.AddHostedService<Quotas.QuotaRefresher>();
        if (hosting.CanStartContainers)
            services.AddHostedService<Hosting.ContainerSleeper>();
        if (hosting.IsWorker)
            services.AddHostedService<Hosting.RemoteEnvironmentsRefresher>();
    }

    /// <summary>Fills <paramref name="options"/>, which holds the defaults, with a configuration section.</summary>
    private static T Read<T>(this IConfiguration configuration, string section, T options) where T : class
    {
        configuration.GetSection(section).Bind(options);
        return options;
    }

    private static void TryAddSingleton<T>(this IServiceCollection services, T instance) where T : class =>
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton(services, instance);

    private static void TryAddScoped<TService, TImplementation>(this IServiceCollection services) where TService : class where TImplementation : class, TService =>
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<TService, TImplementation>(services);

    private static void TryAddSingleton<TService, TImplementation>(this IServiceCollection services) where TService : class where TImplementation : class, TService =>
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<TService, TImplementation>(services);
}

/// <summary>
/// At startup: synchronizes the control plane, loads the active environments (each one synchronizes its schema and loads
/// its installed packages) and, if there are none, creates the default customer and production environment with their
/// first company. A destructive change stops startup with the details.
/// </summary>
internal sealed class EnvironmentsOnStartup(EnvironmentRegistry registry, EnvironmentProvisioner provisioner, IServiceProvider services) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await registry.StartAsync(cancellationToken);
        var worker = registry.WorkerEnvironment is not null;
        if (!worker)
            await provisioner.EnsureDefaultEnvironmentAsync(cancellationToken);
        if (!worker)
            await services.GetRequiredService<Storage.FileStorageSettingsService>().EnsureAsync(
                services.GetRequiredService<IConfiguration>().GetSection(Storage.StorageOptions.Section).Exists(), cancellationToken);
        await ImportLocalFilesAsync(cancellationToken);
        await SyncFileStoresAsync(cancellationToken);
        // Null without Hangfire (tests).
        var recurring = services.GetService<IRecurringJobManager>();
        // Daily cleanup of every environment's file storage, at night (UTC).
        recurring?.AddOrUpdate<Storage.StorageCleanup>(Storage.StorageCleanup.RecurringJobId, "default",
            cleanup => cleanup.RunAsync(CancellationToken.None), Cron.Daily(3), new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
        // Deleted environments and production backups are purged after the retention period.
        if (!worker)
            recurring?.AddOrUpdate<EnvironmentSnapshots>(EnvironmentSnapshots.RecurringJobId, EnvironmentJobs.Queue,
            snapshots => snapshots.PurgeAsync(CancellationToken.None), Cron.Daily(4), new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
        recurring?.AddOrUpdate<ChangeLog.ChangeLogRetention>(ChangeLog.ChangeLogRetention.RecurringJobId, "default",
            retention => retention.RunAsync(CancellationToken.None), Cron.Daily(2), new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
        // Email outbox cleanup: sent and cancelled messages older than the retention period.
        recurring?.AddOrUpdate<Email.EmailRetention>(Email.EmailRetention.RecurringJobId, "default",
            retention => retention.RunAsync(CancellationToken.None), Cron.Daily(2), new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
        // Inbox cleanup: user notifications older than the retention period.
        recurring?.AddOrUpdate<Notifications.NotificationRetention>(Notifications.NotificationRetention.RecurringJobId, "default",
            retention => retention.RunAsync(CancellationToken.None), Cron.Daily(2), new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
        // Job queue log retention. Also removes the Hangfire recurring jobs that [Job(Cron)] registered before the job
        // queue existed.
        recurring?.AddOrUpdate<JobQueue.JobQueueLogRetention>(JobQueue.JobQueueLogRetention.RecurringJobId, "default",
            retention => retention.RunAsync(CancellationToken.None), Cron.Daily(2), new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
        Extensibility.LegacyRecurringJobs.Remove(services);
        // Platform jobs whose type no longer exists would fail every time Hangfire loads them.
        foreach (var removed in new[] { "dotfoundry:license-check", "dotfoundry:license-grace" })
            recurring?.RemoveIfExists(removed);
        // The organizations' storage measurement belongs to the main instance.
        if (!worker)
        {
            var quotas = services.GetRequiredService<Quotas.QuotaOptions>();
            if (quotas.Enabled)
                recurring?.AddOrUpdate<Quotas.QuotaService>(Quotas.QuotaService.RecurringJobId, EnvironmentJobs.Queue,
                    quota => quota.MeasureAsync(CancellationToken.None), MeasureCron(quotas.MeasureEveryMinutes), new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
            else
                recurring?.RemoveIfExists(Quotas.QuotaService.RecurringJobId);
            // Debug snapshots are deleted after the retention period.
            recurring?.AddOrUpdate<Debugging.DebugSessions>(Debugging.DebugSessions.RecurringJobId, "default",
                sessions => sessions.PurgeAsync(CancellationToken.None), Cron.Daily(3), new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
        }
        // Update checks for installed extensions, in each environment's galleries.
        recurring?.AddOrUpdate<Extensions.Gallery.GalleryUpdateJob>(Extensions.Gallery.GalleryUpdateJob.RecurringJobId, "default",
            job => job.CheckAllAsync(CancellationToken.None), Cron.Daily(Math.Clamp(services.GetRequiredService<Extensions.Gallery.PackageFeedOptions>().UpdateCheckHourUtc, 0, 23)),
            new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
    }

    /// <summary>
    /// With the database store, files left in the local folder by the local store (an installation switching to the
    /// default) are moved into the databases of the loaded environments, so nothing is lost and no manual step is needed.
    /// </summary>
    private async Task ImportLocalFilesAsync(CancellationToken cancellationToken)
    {
        var settings = services.GetRequiredService<Storage.FileStorageSettingsService>();
        var options = settings.Current;
        // Only while older files count as being in the database: otherwise the folder holds files a migration still has to move.
        if (settings.BuiltIn(options.Store) is not Storage.DatabaseBlobStore database || options.LegacyStore != Storage.FileStoreCodes.Database
            || !Directory.Exists(Path.Combine(Path.GetFullPath(options.LocalPath), "env")))
            return;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger<Storage.DatabaseBlobStore>();
        try
        {
            await database.ImportAsync(new Storage.LocalDiskBlobStore(options.LocalPath), registry.Environments.Where(e => !e.IsControlPlane).Select(e => e.DatabaseName), logger, cancellationToken);
        }
        catch (Exception ex) when (ex is Storage.StorageException or IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "The files in {Path} could not be moved into the database; they stay there and the move is retried on the next start.", options.LocalPath);
        }
    }

    /// <summary>
    /// Records the file stores each loaded environment's extensions declare, so the Admin center can offer them, and keeps
    /// the record current when the environment's extensions change.
    /// </summary>
    private async Task SyncFileStoresAsync(CancellationToken cancellationToken)
    {
        var stores = services.GetRequiredService<Storage.FileStores>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger<Storage.FileStores>();
        foreach (var environment in registry.Environments.Where(e => !e.IsControlPlane))
        {
            try
            {
                await stores.SyncAsync(environment, cancellationToken);
            }
            catch (Npgsql.NpgsqlException ex)
            {
                logger.LogWarning(ex, "The file stores of {Environment} could not be recorded.", environment.Name);
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Every N minutes, as a cron expression: hourly for 60 or more.</summary>
    internal static string MeasureCron(int minutes) => minutes is > 0 and < 60 ? $"*/{minutes} * * * *" : Cron.Hourly();
}
