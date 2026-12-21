using System.Reflection;

namespace DotFoundry.Runtime;

/// <summary>How the platform starts on this host.</summary>
public sealed class PlatformOptions
{
    /// <summary>
    /// Name of the connection string (Aspire injects it as <c>ConnectionStrings:dotfoundry</c>). That database is the
    /// control plane (customers, environments, Hangfire); environment databases are created on the same server with that
    /// user, which therefore needs the CREATEDB privilege.
    /// </summary>
    public string ConnectionStringName { get; set; } = "dotfoundry";

    /// <summary>Name sessions use to refer to the control plane (the admin center).</summary>
    public string ControlEnvironmentName { get; set; } = "admin";

    /// <summary>
    /// Default platform time zone (<c>DotFoundry:TimeZone</c>, an IANA identifier such as <c>Europe/Madrid</c>), used
    /// when there is no user, browser or environment time zone. Null means UTC. See <see cref="UserTimeZone"/>.
    /// </summary>
    public string? TimeZone { get; set; }

    /// <summary>Prefix of the environment databases: <c>{prefix}{customer}_{environment}</c>.</summary>
    public string EnvironmentDatabasePrefix { get; set; } = "dotfoundry_env_";

    /// <summary>
    /// If the control plane is empty at startup, this customer and production environment are created with their first
    /// company, so the platform is usable without going through the admin center.
    /// </summary>
    public string DefaultCustomerCode { get; set; } = "default";
    public string DefaultCustomerName { get; set; } = "Default customer";
    public string DefaultEnvironmentName { get; set; } = "production";
    public string DefaultCompanyName { get; set; } = "Main";

    /// <summary>
    /// Extensions compiled into the host, used to test an extension; environments also load the packages installed
    /// in their database.
    /// </summary>
    public List<Assembly> Extensions { get; } = [];

    /// <summary>
    /// System extensions besides the platform itself: like the platform, they load in every environment and in the
    /// control plane. Security adds its own here, with the user, role, permission and API client pages.
    /// </summary>
    public List<Assembly> SystemExtensions { get; } = [];

    /// <summary>
    /// Registrations added to each environment's extension service container after the extensions' own
    /// (<c>IExtensionStartup</c>), so they replace them. Used by the test kit (<c>ReplaceService</c>), not by the host.
    /// </summary>
    public Action<Microsoft.Extensions.DependencyInjection.IServiceCollection>? ExtensionServiceOverrides { get; set; }

    /// <summary>
    /// Days a deleted environment's database and the production backups taken before an extension upgrade are kept;
    /// after that, the daily <c>dotfoundry:environment-snapshots</c> job removes them. See <c>EnvironmentSnapshots</c>.
    /// </summary>
    public int SnapshotRetentionDays { get; set; } = 7;

    /// <summary>
    /// Maximum time a transaction waits for another to release a locked row (<c>DotFoundry:Data:LockTimeout</c>, 10 s).
    /// After that, the user is told another session is changing that record and the transaction rolls back.
    /// </summary>
    public TimeSpan LockTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Times a job run is repeated after a transient database failure (lock timeout, deadlock, serialization failure;
    /// <c>DotFoundry:JobQueue:TransientRetries</c>, 2), after 1 and 5 seconds. These retries do not use the entry's
    /// attempts. A run that already committed part of its work is not repeated. 0 turns them off.
    /// </summary>
    public int JobTransientRetries { get; set; } = 2;

    /// <summary>
    /// Hours an API <c>Idempotency-Key</c> and its response are kept for replay (<c>DotFoundry:Api:IdempotencyHours</c>, 24).
    /// </summary>
    public int IdempotencyHours { get; set; } = 24;

    /// <summary>
    /// Maximum connections per environment when the connection string does not set <c>Maximum Pool Size</c>. With N
    /// active environments, N times this number (plus the control plane and Hangfire connections) must fit in
    /// PostgreSQL's <c>max_connections</c>.
    /// </summary>
    public int EnvironmentMaxPoolSize { get; set; } = 20;

    /// <summary>
    /// Maximum time a question to the user (<c>Dialog.ConfirmAsync</c>) waits (<c>DotFoundry:Dialogs:Timeout</c>, 10 min).
    /// Without an answer it counts as cancelled and the work waiting on it rolls back (<c>DF0206</c>).
    /// </summary>
    public TimeSpan DialogTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Days a user notification is kept in the inbox, read or not (<c>DotFoundry:Notifications:RetentionDays</c>, 90); the
    /// nightly <c>dotfoundry:notification-retention</c> job deletes older ones. 0 keeps them all.
    /// </summary>
    public int NotificationRetentionDays { get; set; } = 90;

    /// <summary>Back up a production environment's database before upgrading an extension. The test kit turns it off.</summary>
    public bool BackupBeforeUpgrade { get; set; } = true;

    /// <summary>
    /// The environment this process serves alone, as its container (<c>DotFoundry:Hosting:Environment</c>); null on the
    /// main instance. See <see cref="Hosting.HostingOptions"/>.
    /// </summary>
    public string? WorkerEnvironment { get; set; }

    /// <summary>Synchronize the PostgreSQL schema at startup.</summary>
    public bool SynchronizeSchemaOnStartup { get; set; } = true;

    /// <summary>Run the Hangfire server in this process (queues <c>default</c>, <c>validation</c> and <c>environments</c>).</summary>
    public bool RunJobServer { get; set; } = true;

    /// <summary>Why the platform could not move from a superuser to its own application role on startup (<c>DF0125</c>).</summary>
    internal string? ApplicationRoleFailure { get; set; }
}
