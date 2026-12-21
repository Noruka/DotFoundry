namespace DotFoundry.Runtime.Hosting;

/// <summary>Which provider starts the containers of the environments that run in their own container.</summary>
public enum ContainerProvider
{
    /// <summary>No containers: every environment runs inside the main instance.</summary>
    None,
    /// <summary>The Docker Engine API of the host (socket or a socket proxy), as with Docker Compose or Coolify.</summary>
    Docker,
}

/// <summary>
/// Container per environment (<c>DotFoundry:Hosting</c>). The same image runs as the main instance (gateway: sign-in,
/// admin center, routing, provisioning and the environments that stay in process) or, with <see cref="Environment"/>
/// set, as the worker of a single environment, which the gateway starts, routes to and stops. See docs/hosting.md.
/// </summary>
public sealed class HostingOptions
{
    public const string Section = "DotFoundry:Hosting";

    /// <summary>Set by the gateway on the containers it starts: this process serves only this environment.</summary>
    public string? Environment { get; set; }

    /// <summary>The database of <see cref="Environment"/>, also set by the gateway.</summary>
    public string? Database { get; set; }

    /// <summary>Background jobs the worker runs at the same time (from its tier); zero means Hangfire's default.</summary>
    public int ParallelJobs { get; set; }

    /// <summary>Who starts environment containers; <see cref="ContainerProvider.None"/> keeps every environment in process.</summary>
    public ContainerProvider Provider { get; set; }

    /// <summary>Where new environments run unless the admin center says otherwise; a container needs a <see cref="Provider"/>.</summary>
    public DotFoundry.ControlPlane.EnvironmentHosting NewEnvironments { get; set; }

    /// <summary>Minutes without requests before a container environment that is not always on is stopped.</summary>
    public int IdleMinutes { get; set; } = 30;

    /// <summary>How long a request waits for a stopped environment to start before it gets a 503 with Retry-After.</summary>
    public TimeSpan StartTimeout { get; set; } = TimeSpan.FromSeconds(90);

    public DockerHostingOptions Docker { get; set; } = new();

    /// <summary>
    /// Name and value of the connection string environment containers get instead of the main instance's: set at startup
    /// to the platform's own role (never a superuser), so a worker does not carry the configured administrator password.
    /// </summary>
    public (string Name, string Value)? WorkerConnectionString { get; set; }

    /// <summary>Whether this process is the worker of a single environment.</summary>
    public bool IsWorker => !string.IsNullOrWhiteSpace(Environment);

    /// <summary>Whether this process is a gateway that can start environment containers.</summary>
    public bool CanStartContainers => !IsWorker && Provider != ContainerProvider.None;
}

/// <summary>The Docker provider (<c>DotFoundry:Hosting:Docker</c>).</summary>
public sealed class DockerHostingOptions
{
    /// <summary>
    /// The Docker Engine API: <c>unix:///var/run/docker.sock</c> (the socket mounted in the container) or
    /// <c>http://docker-proxy:2375</c> (a socket proxy, recommended).
    /// </summary>
    public string Endpoint { get; set; } = "unix:///var/run/docker.sock";

    /// <summary>
    /// The container whose image, environment variables, volumes and network the environment containers copy. Empty: this
    /// container (its host name).
    /// </summary>
    public string? Template { get; set; }

    /// <summary>Image of the environment containers; empty means the image of <see cref="Template"/>.</summary>
    public string? Image { get; set; }

    /// <summary>
    /// Network the environment containers join; empty means the first network of <see cref="Template"/> that cannot reach
    /// <see cref="Endpoint"/>. A network shared with the Docker API is refused (<c>DF0634</c>): a worker there could
    /// start containers on the host.
    /// </summary>
    public string? Network { get; set; }

    /// <summary>
    /// Prefixes of more environment variables the environment containers do not copy, besides the ones they never get
    /// (<c>DOTFOUNDRY_ADMIN_*</c>, <c>POSTGRES_*</c>, <c>PGPASSWORD</c>, <c>DotFoundry__Hosting__*</c> and the
    /// connection string, replaced by the platform role's).
    /// </summary>
    public List<string> WithheldVariables { get; set; } = [];

    /// <summary>Prefix of the container names: <c>dotfoundry-env-{environment}</c>.</summary>
    public string ContainerPrefix { get; set; } = "dotfoundry-env-";

    /// <summary>Port the environment containers listen on.</summary>
    public int Port { get; set; } = 8080;
}

/// <summary>Container per environment error codes (DF0440–DF0449). Not metadata compiler errors.</summary>
public static class HostingErrors
{
    /// <summary>An environment was moved to a container, but no container provider is configured.</summary>
    public const string NoProvider = "DF0440";

    /// <summary>The provider could not create or start the environment's container.</summary>
    public const string StartFailed = "DF0441";

    /// <summary>The environment's container did not answer within the start timeout.</summary>
    public const string NotReady = "DF0442";

    /// <summary>A worker started without its environment and database, or its environment is not active.</summary>
    public const string WorkerConfiguration = "DF0443";

    /// <summary>The Docker provider does not know which image to use: no template container and no image configured.</summary>
    public const string NoImage = "DF0444";

    /// <summary>Only platform staff move an environment between the main instance and a container, and only an active one.</summary>
    public const string MoveNotAllowed = "DF0445";
}

/// <summary>A container provider failure (DF0441, DF0444).</summary>
public sealed class ContainerHostingException(string message, Exception? inner = null) : Exception(message, inner);
