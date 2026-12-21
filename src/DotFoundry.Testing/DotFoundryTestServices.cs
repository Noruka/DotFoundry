using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Api.Webhooks;
using DotFoundry.Runtime.Branding;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Runtime.Security;
using DotFoundry.Security;

namespace DotFoundry.Testing;

/// <summary>
/// The platform services as <c>AddDotFoundryPlatform</c> registers them, without Hangfire or web: the control plane is
/// the test database and environments are created as databases prefixed with its name. Each test session scope sets
/// who acts (user and permissions); if unset, the development user with all permissions. Used by
/// <see cref="DotFoundryTestEnvironment"/> and the platform's own tests.
/// </summary>
public static class DotFoundryTestServices
{
    /// <param name="services">The container to fill.</param>
    /// <param name="options">The platform options (extensions, environment database prefix).</param>
    /// <param name="controlConnectionString">The control plane database.</param>
    /// <param name="clock">The clock of the platform and the extensions.</param>
    /// <param name="storagePath">The file storage folder (local disk).</param>
    /// <param name="jobs">Where to record enqueued jobs; null uses the Hangfire client that enqueues nothing.</param>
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
        // Who acts and with which permissions: each test session sets it; platform scopes (jobs, install) can do
        // everything.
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
        // Admin center: organization members and the customer cache.
        services.AddSingleton<OrganizationMembers>();
        services.AddDotFoundryBranding();
        services.AddSingleton<DotFoundry.Runtime.Environments.CustomerDirectory>();
        services.AddScoped<IAdminCenterAccess, AllowAllAdminCenterAccess>();
        // Container per environment off and quotas off unless the test registers its own options first.
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton(services, new DotFoundry.Runtime.Hosting.HostingOptions());
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton(services, new DotFoundry.Runtime.Quotas.QuotaOptions());
        services.AddSingleton<DotFoundry.Runtime.Quotas.QuotaState>();
        services.AddScoped<DotFoundry.Runtime.Quotas.QuotaService>();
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
        services.AddScoped<DotFoundry.Runtime.Actions.ErrorFixRunner>();
        services.AddSingleton<DotFoundry.Runtime.Notifications.NotificationSignals>();
        services.AddScoped<DotFoundry.Runtime.Notifications.NotificationInbox>();
        services.AddScoped<DotFoundry.Runtime.Notifications.NotificationActionRunner>();
        services.AddScoped<DotFoundry.Runtime.Pages.PageRecordsRunner>();
        // User dialogs and page triggers: no UI surface until the test provides answers (TestSession.Answer).
        services.AddScoped<DotFoundry.Runtime.Dialogs.DialogPresenter>();
        services.AddScoped<DotFoundry.Runtime.Pages.PageStateStore>();
        services.AddScoped<DotFoundry.Runtime.Pages.PageTriggerRunner>();
        services.AddScoped<DotFoundry.Runtime.Pages.WizardRunner>();
        services.AddScoped<DotFoundry.Runtime.Pages.WorksheetService>();
        services.AddScoped<DotFoundry.Runtime.Extensibility.ComputedFieldsRunner>();
        services.AddScoped<DotFoundry.Runtime.Api.ApiService>();
        services.AddScoped<DotFoundry.Runtime.Mcp.McpService>();
        services.AddScoped<DotFoundry.Runtime.Planning.PlanningService>();
        // Excel in lists: without an engine (AddDotFoundryReporting adds it), lists do not offer it.
        services.AddSingleton(new DotFoundry.Runtime.Excel.ExcelLimits());
        services.AddScoped<DotFoundry.Runtime.Excel.ExcelListService>();
        services.AddScoped<DotFoundry.Files.IExcelExport, DotFoundry.Runtime.Excel.ExcelExport>();
        services.AddScoped<DotFoundry.Runtime.Actions.IPageActionAuthorizer>(provider => new DotFoundry.Security.Services.PermissionActionAuthorizer(provider.GetRequiredService<IPermissions>()));
        // A job queue entry runs as whoever set it to ready; in tests there are no users to impersonate.
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<DotFoundry.Runtime.Security.IUserImpersonation, DotFoundry.Runtime.Security.NoUserImpersonation>(services);
        DotFoundry.Runtime.JobQueue.JobQueueServiceCollectionExtensions.AddDotFoundryJobQueue(services, new DotFoundry.Runtime.JobQueue.JobQueueOptions(), dispatch: false);
        services.AddSingleton<ExtensionLifecycleRunner>();
        services.AddSingleton<IPermissionSetSync, NoPermissionSetSync>();
        services.AddSingleton<Hangfire.IBackgroundJobClient, NoBackgroundJobs>();
        // Files in a temporary folder of the test database (local disk, as in development).
        var storage = new DotFoundry.Runtime.Storage.StorageOptions { LocalPath = storagePath };
        services.AddSingleton(storage);
        // The platform's settings and stores as in a host, with every built-in store answered by that folder.
        services.AddSingleton<DotFoundry.Runtime.Storage.IBlobStore>(new DotFoundry.Runtime.Storage.LocalDiskBlobStore(storage.LocalPath));
        services.AddSingleton<DotFoundry.Runtime.Storage.FileStorageSettingsService>();
        services.AddSingleton<DotFoundry.Runtime.Storage.FileStores>();
        services.AddSingleton<DotFoundry.Runtime.Storage.FileMigrationRunner>();
        services.AddSingleton<DotFoundry.Runtime.Storage.FileMigrations>();
        services.AddSingleton<DotFoundry.Runtime.Http.PrivateNetworkRules>();
        // Telemetry: every event is recorded for the test; publishers receive nothing unless the test registers a sink first.
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton(services, new DotFoundry.Runtime.Telemetry.TelemetryOptions());
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<DotFoundry.Runtime.Telemetry.ITelemetryPublisherSink>(services, DotFoundry.Runtime.Telemetry.NullTelemetryPublisher.Instance);
        services.AddSingleton<DotFoundry.Runtime.Telemetry.ExtensionTelemetrySettings>();
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton(services, new TestTelemetry());
        services.AddSingleton<DotFoundry.Runtime.Telemetry.TelemetryRecorder>(provider => provider.GetRequiredService<TestTelemetry>().Recorder);
        services.AddSingleton<DotFoundry.Runtime.Telemetry.ExtensionTelemetry>();
        services.AddTableSource<DotFoundry.Runtime.Platform.PlatformExtensionTelemetry, DotFoundry.Runtime.Platform.PlatformExtensionTelemetrySource>();
        services.AddTableSource<DotFoundry.Runtime.Platform.PlatformSentTelemetryEvent, DotFoundry.Runtime.Platform.PlatformSentTelemetryEventSource>();
        services.AddScoped(provider => DotFoundry.Runtime.Storage.EnvironmentFileStores.For(provider.GetRequiredService<DotFoundry.Runtime.Storage.FileStores>(),
            provider.GetRequiredService<EnvironmentAccessor>().Current));
        services.AddScoped(provider => new DotFoundry.Runtime.Storage.FileStorage(provider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(),
            provider.GetRequiredService<DotFoundry.Runtime.Storage.EnvironmentFileStores>(), provider.GetService<IPermissions>(), provider.GetService<DotFoundry.Extensions.ICurrentUser>()));
        services.AddScoped<DotFoundry.Files.IFileStorage>(provider => provider.GetRequiredService<DotFoundry.Runtime.Storage.FileStorage>());
        services.AddSingleton<DotFoundry.Runtime.Storage.StorageCleanup>();
        // Change log without the background service: IChangeLog.FlushAsync writes it (the test decides when).
        DotFoundry.Runtime.ChangeLog.ChangeLogServiceCollectionExtensions.AddDotFoundryChangeLog(services, runWriter: false);
        // API webhooks without the background service (a test calls WebhookDispatcher.RunOnceAsync); test receivers use
        // http and made-up host names that never resolve (each test replaces the HTTP handler).
        services.AddDotFoundryWebhooks(new DotFoundry.Runtime.Api.Webhooks.WebhookOptions { AllowHttp = true }, dispatch: false);
        DotFoundry.Runtime.Http.OutboundHttpServiceCollectionExtensions.AddDotFoundryOutboundHttp(services, new DotFoundry.Runtime.Http.OutboundOptions());
        // Email without the background service: a test calls EmailDispatcher.RunOnceAsync (or its environment's
        // RunAsync).
        DotFoundry.Runtime.Email.EmailServiceCollectionExtensions.AddDotFoundryEmail(services, new DotFoundry.Runtime.Email.EmailOptions(), dispatch: false);
        return services;
    }

    /// <summary>
    /// Sets who acts in a scope: their user and permissions (if not given, all of them, as for the platform).
    /// </summary>
    public static void UseIdentity(IServiceProvider scope, ICurrentUser user, IPermissions? permissions = null)
        => scope.GetRequiredService<TestIdentityHolder>().Identity = new TestIdentity(user, permissions ?? AllowAllPermissions.Instance);

    /// <summary>A Hangfire client that enqueues nothing: in tests, jobs are run by hand.</summary>
    private sealed class NoBackgroundJobs : Hangfire.IBackgroundJobClient
    {
        public string Create(Hangfire.Common.Job job, Hangfire.States.IState state) => Guid.NewGuid().ToString("N");
        public bool ChangeState(string jobId, Hangfire.States.IState state, string expectedState) => true;
    }
}
