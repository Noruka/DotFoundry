using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.ControlPlane;
using Customer = Acme.Customers.Customer;
using DotFoundry.Data;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Hosting;
using DotFoundry.Runtime.JobQueue;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Container per environment: the Docker provider's requests, environments moved to a container and back, the worker
/// that serves a single environment, and waking and stopping containers.
/// </summary>
public class ContainerHostingTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Environment_containers_never_join_the_network_of_the_Docker_API()
    {
        var docker = new FakeDocker();
        docker.Containers["gateway"] = JsonNode.Parse("""
            {
              "Image": "sha256:abc",
              "Config": { "Env": [] },
              "NetworkSettings": { "Networks": {
                "docker-api": { "IPAddress": "172.20.0.5", "IPPrefixLen": 16 },
                "internal": { "IPAddress": "172.21.0.5", "IPPrefixLen": 16 } } }
            }
            """)!;
        Task<IPAddress[]> Proxy(string host, CancellationToken _) => Task.FromResult(host == "docker-proxy" ? new[] { IPAddress.Parse("172.20.0.9") } : []);
        HostingOptions Options(string? network = null) => new() { Provider = ContainerProvider.Docker, Docker = { Template = "gateway", Endpoint = "http://docker-proxy:2375", Network = network } };

        using (var containers = new DockerEnvironmentContainers(Options(), NullLogger<DockerEnvironmentContainers>.Instance, docker) { Resolve = Proxy })
            await containers.StartAsync(new ContainerSpec("acme-prod", "db", null));
        Assert.Equal("internal", Assert.Single(docker.Created).Body["HostConfig"]!["NetworkMode"]!.GetValue<string>());

        using (var configured = new DockerEnvironmentContainers(Options("docker-api"), NullLogger<DockerEnvironmentContainers>.Instance, docker) { Resolve = Proxy })
            Assert.Contains(DotFoundry.Runtime.Security.SecurityHardeningErrors.WorkerNetworkUnsafe,
                (await Assert.ThrowsAsync<ContainerHostingException>(() => configured.StartAsync(new ContainerSpec("other", "db", null)))).Message);

        docker.Containers["gateway"]!["NetworkSettings"]!["Networks"]!.AsObject().Remove("internal");
        using (var shared = new DockerEnvironmentContainers(Options(), NullLogger<DockerEnvironmentContainers>.Instance, docker) { Resolve = Proxy })
            Assert.Contains(DotFoundry.Runtime.Security.SecurityHardeningErrors.WorkerNetworkUnsafe,
                (await Assert.ThrowsAsync<ContainerHostingException>(() => shared.StartAsync(new ContainerSpec("other", "db", null)))).Message);
    }

    [Fact]
    public async Task Docker_provider_copies_the_template_container_and_applies_the_tier()
    {
        var docker = new FakeDocker();
        docker.Containers["gateway"] = JsonNode.Parse("""
            {
              "Image": "sha256:abc",
              "Config": { "Env": ["HOSTNAME=gateway", "ConnectionStrings__dotfoundry=Host=db;Username=dotfoundry;Password=superuser", "DotFoundry__Hosting__Provider=Docker",
                                  "DotFoundry__EnvironmentMaxPoolSize=20", "DOTFOUNDRY_ADMIN_PASSWORD=first-admin", "POSTGRES_PASSWORD=superuser", "PGPASSWORD=superuser",
                                  "Mail__Secret=withheld-too", "DOTFOUNDRY_KEYS_PATH=/app/keys", "Storage__Provider=Database"],
                          "Labels": { "traefik.enable": "true" } },
              "Mounts": [
                { "Type": "volume", "Name": "dotfoundry-keys", "Destination": "/app/keys", "RW": true },
                { "Type": "bind", "Source": "/var/run/docker.sock", "Destination": "/var/run/docker.sock", "RW": true },
                { "Type": "volume", "Name": "dotfoundry-files", "Destination": "/app/files", "RW": false }
              ],
              "NetworkSettings": { "Networks": { "coolify": {} } }
            }
            """)!;
        var options = new HostingOptions
        {
            Provider = ContainerProvider.Docker, Docker = { Template = "gateway", WithheldVariables = ["Mail__"] },
            WorkerConnectionString = ("dotfoundry", "Host=db;Username=dotfoundry_app;Password=derived"),
        };
        using var containers = new DockerEnvironmentContainers(options, NullLogger<DockerEnvironmentContainers>.Instance, docker);
        var tier = new EnvironmentTier { Code = "m", Name = "Medium", CpuCores = 1.5m, MemoryMb = 1024, MaxConnections = 8, ParallelJobs = 3 };

        var address = await containers.StartAsync(new ContainerSpec("acme-prod", "dotfoundry_env_acme_prod", tier));

        Assert.Equal(new Uri("http://dotfoundry-env-acme-prod:8080/"), address);
        var create = Assert.Single(docker.Created);
        Assert.Equal("dotfoundry-env-acme-prod", create.Name);
        Assert.Equal("sha256:abc", create.Body["Image"]!.GetValue<string>());
        var env = create.Body["Env"]!.AsArray().Select(v => v!.GetValue<string>()).ToList();
        // The platform role's connection, never the superuser's, and none of the instance's bootstrap secrets.
        Assert.Contains("ConnectionStrings__dotfoundry=Host=db;Username=dotfoundry_app;Password=derived", env);
        Assert.DoesNotContain(env, v => v.Contains("superuser") || v.Contains("first-admin") || v.StartsWith("Mail__"));
        Assert.Contains("Storage__Provider=Database", env);
        Assert.Contains("DotFoundry__Hosting__Environment=acme-prod", env);
        Assert.Contains("DotFoundry__Hosting__Database=dotfoundry_env_acme_prod", env);
        Assert.Contains("DotFoundry__Hosting__ParallelJobs=3", env);
        Assert.Contains("DotFoundry__EnvironmentMaxPoolSize=8", env);
        Assert.DoesNotContain(env, v => v.StartsWith("HOSTNAME=") || v == "DotFoundry__Hosting__Provider=Docker" || v == "DotFoundry__EnvironmentMaxPoolSize=20");
        // Not the gateway's labels (the public proxy would route to it), but its own.
        var labels = create.Body["Labels"]!.AsObject();
        Assert.False(labels.ContainsKey("traefik.enable"));
        Assert.Equal("acme-prod", labels[DockerEnvironmentContainers.EnvironmentLabel]!.GetValue<string>());
        var host = create.Body["HostConfig"]!;
        Assert.Equal(["dotfoundry-keys:/app/keys:ro", "dotfoundry-files:/app/files:ro"], host["Binds"]!.AsArray().Select(b => b!.GetValue<string>()));
        Assert.Equal(1_500_000_000L, host["NanoCpus"]!.GetValue<long>());
        Assert.Equal(1024L * 1024 * 1024, host["Memory"]!.GetValue<long>());
        Assert.Equal("coolify", host["NetworkMode"]!.GetValue<string>());
        Assert.Equal("dotfoundry-env-acme-prod", create.Body["NetworkingConfig"]!["EndpointsConfig"]!["coolify"]!["Aliases"]![0]!.GetValue<string>());
        Assert.Equal(ContainerState.Running, await containers.StateAsync("acme-prod"));

        // Started again with the same image: nothing is created. After an upgrade (another image), it is recreated.
        await containers.StartAsync(new ContainerSpec("acme-prod", "dotfoundry_env_acme_prod", tier));
        Assert.Single(docker.Created);
        docker.Containers["gateway"]!["Image"] = "sha256:def";
        using var upgraded = new DockerEnvironmentContainers(options, NullLogger<DockerEnvironmentContainers>.Instance, docker);
        await upgraded.StartAsync(new ContainerSpec("acme-prod", "dotfoundry_env_acme_prod", null));
        Assert.Equal(2, docker.Created.Count);
        Assert.Contains("DELETE containers/dotfoundry-env-acme-prod?force=true", docker.Calls);

        // A configured image that is not on the host is pulled first.
        var pulled = new FakeDocker { MissingImage = "ghcr.io/example/dotfoundry:0.2.0" };
        using var registryImage = new DockerEnvironmentContainers(new HostingOptions { Provider = ContainerProvider.Docker, Docker = { Template = "none", Image = "ghcr.io/example/dotfoundry:0.2.0" } },
            NullLogger<DockerEnvironmentContainers>.Instance, pulled);
        await registryImage.StartAsync(new ContainerSpec("sandbox", "db", null));
        Assert.Contains("POST images/create?fromImage=ghcr.io%2Fexample%2Fdotfoundry&tag=0.2.0", pulled.Calls);

        await containers.StopAsync("acme-prod");
        Assert.Equal(ContainerState.Stopped, await containers.StateAsync("acme-prod"));
        await containers.RemoveAsync("acme-prod");
        await containers.RemoveAsync("acme-prod");
        Assert.Equal(ContainerState.Missing, await containers.StateAsync("acme-prod"));

        // Without a template container or an image, it says what to configure.
        using var lost = new DockerEnvironmentContainers(new HostingOptions { Docker = { Template = "missing" } }, NullLogger<DockerEnvironmentContainers>.Instance, new FakeDocker());
        var error = await Assert.ThrowsAsync<ContainerHostingException>(() => lost.StartAsync(new ContainerSpec("x", "y", null)));
        Assert.Contains(HostingErrors.NoImage, error.Message);
    }

    [Fact]
    public async Task Environments_move_to_a_container_and_back_and_a_worker_serves_only_its_own()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero));
        var fake = new FakeContainers();
        await using var provider = PlatformServices.Build(pg, clock, services => AddContainers(services, fake), typeof(Customer).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        var provisioner = provider.GetRequiredService<EnvironmentProvisioner>();
        await using var control = PlatformServices.Session(provider, registry.ControlPlane, company: null);
        var service = control.ServiceProvider.GetRequiredService<ControlPlaneService>();

        // A sandbox created in its own container is prepared in process and then left to its container.
        await service.RequestCreateAsync("default", "boxed-new", EnvironmentType.Sandbox, "Main", hosting: EnvironmentHosting.Container);
        await provisioner.CreateAsync("boxed-new", "Main");
        Assert.Null(registry.Find("boxed-new"));
        var created = registry.FindRemote("boxed-new")!;
        Assert.Equal(EnvironmentHosting.Container, created.Hosting);
        Assert.False(created.IsAlwaysOn);
        Assert.Contains(registry.All, e => e.Name == "boxed-new");
        Assert.Same(created, registry.Describe("boxed-new"));

        // A sandbox in process with a ready job queue entry, moved to a container.
        await service.RequestCreateAsync("default", "boxed", EnvironmentType.Sandbox, "Main");
        await provisioner.CreateAsync("boxed", "Main");
        await using (var session = PlatformServices.Session(provider, registry.Find("boxed")!, company: null))
        {
            await using var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
            context.Add(new JobQueueEntry { Id = Guid.CreateVersion7(), Job = "due", Status = JobQueueStatus.Ready, EarliestStartAt = clock.GetUtcNow() });
            await context.SaveChangesAsync();
        }
        await service.RequestMoveAsync("boxed", EnvironmentHosting.Container);
        await provisioner.MoveAsync("boxed", EnvironmentHosting.Container);
        var boxed = registry.FindRemote("boxed")!;

        // The due entry wakes it; with no traffic and nothing due it is stopped after its idle minutes.
        var sleeper = ActivatorUtilities.CreateInstance<ContainerSleeper>(provider);
        await sleeper.RunOnceAsync(CancellationToken.None);
        Assert.Equal(["start boxed"], fake.Calls);
        var state = provider.GetRequiredService<ContainerEnvironments>();
        Assert.True(state.Find("boxed")!.Running);
        await ClearJobsAsync(registry, "boxed");
        clock.Advance(TimeSpan.FromMinutes(31));
        using (await state.AcquireAsync(boxed, CancellationToken.None))
        {
            clock.Advance(TimeSpan.FromMinutes(31));
            await sleeper.RunOnceAsync(CancellationToken.None);
            Assert.True(state.Find("boxed")!.Running);
        }
        await sleeper.RunOnceAsync(CancellationToken.None);
        Assert.True(state.Find("boxed")!.Running);
        clock.Advance(TimeSpan.FromMinutes(31));
        await sleeper.RunOnceAsync(CancellationToken.None);
        Assert.False(state.Find("boxed")!.Running);
        Assert.Equal(["start boxed", "stop boxed"], fake.Calls);

        // Always on: started even without work.
        await service.SetSizeAsync("boxed", null, alwaysOn: true, staff: true);
        await sleeper.RunOnceAsync(CancellationToken.None);
        Assert.Equal("start boxed", fake.Calls[^1]);

        // Production moves to a container (a job) and back; the move needs an active environment.
        await service.RequestMoveAsync("production", EnvironmentHosting.Container);
        await provisioner.MoveAsync("production", EnvironmentHosting.Container);
        Assert.Null(registry.Find("production"));
        Assert.True(registry.FindRemote("production")!.IsAlwaysOn);
        var moved = Assert.Single(await service.ListEnvironmentsAsync(), e => e.Environment.Name == "production");
        Assert.Equal(EnvironmentHosting.Container, moved.Environment.Hosting);
        Assert.StartsWith("OK", moved.Environment.StatusMessage);
        var again = await Assert.ThrowsAsync<PlatformException>(() => service.RequestMoveAsync("production", EnvironmentHosting.Container));
        Assert.Contains(HostingErrors.MoveNotAllowed, again.Message);
        await provisioner.MoveAsync("production", EnvironmentHosting.InProcess);
        Assert.NotNull(registry.Find("production"));
        Assert.Null(registry.FindRemote("production"));
        Assert.Contains("remove production", fake.Calls);

        // An environment's container: it loads only its own environment (even though it is a container one) and lists
        // the others.
        await using (var worker = PlatformServices.Build(pg, clock, services => AddContainers(services, new FakeContainers()), typeof(Customer).Assembly))
        {
            worker.GetRequiredService<PlatformOptions>().WorkerEnvironment = "boxed";
            var workerRegistry = worker.GetRequiredService<EnvironmentRegistry>();
            await workerRegistry.StartAsync();
            Assert.Equal(["boxed"], workerRegistry.Environments.Select(e => e.Name));
            Assert.Same(workerRegistry.Find("boxed"), workerRegistry.Default);
            Assert.Contains(workerRegistry.Remote, e => e.Name == "production");
        }
        await using (var lost = PlatformServices.Build(pg, clock, typeof(Customer).Assembly))
        {
            lost.GetRequiredService<PlatformOptions>().WorkerEnvironment = "nowhere";
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => lost.GetRequiredService<EnvironmentRegistry>().StartAsync());
            Assert.Contains(HostingErrors.WorkerConfiguration, error.Message);
        }

        // Deleting a container environment removes its container.
        await service.RequestDeleteAsync("boxed");
        await provisioner.DeleteAsync("boxed");
        Assert.Contains("remove boxed", fake.Calls);
        Assert.Null(registry.Describe("boxed"));
    }

    [Fact]
    public async Task Without_a_container_provider_environments_cannot_go_to_a_container()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero));
        await using var provider = PlatformServices.Build(pg, clock, typeof(Customer).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        await using var control = PlatformServices.Session(provider, registry.ControlPlane, company: null);
        var service = control.ServiceProvider.GetRequiredService<ControlPlaneService>();
        var create = await Assert.ThrowsAsync<PlatformException>(() => service.RequestCreateAsync("default", "boxed", EnvironmentType.Sandbox, "Main", hosting: EnvironmentHosting.Container));
        Assert.Contains(HostingErrors.NoProvider, create.Message);
        var move = await Assert.ThrowsAsync<PlatformException>(() => service.RequestMoveAsync("production", EnvironmentHosting.Container));
        Assert.Contains(HostingErrors.NoProvider, move.Message);
        Assert.Equal(EnvironmentHosting.InProcess, Assert.Single(await service.ListEnvironmentsAsync(), e => e.Environment.Name == "production").Environment.Hosting);
    }

    private static void AddContainers(IServiceCollection services, FakeContainers fake)
    {
        services.AddSingleton(new HostingOptions { Provider = ContainerProvider.Docker, StartTimeout = TimeSpan.FromSeconds(5) });
        services.AddSingleton<IEnvironmentContainers>(fake);
        services.AddSingleton<IHttpClientFactory>(new AliveClients());
        services.AddSingleton<ContainerEnvironments>();
    }

    private static async Task ClearJobsAsync(EnvironmentRegistry registry, string environment)
    {
        await using var connection = new Npgsql.NpgsqlConnection(registry.ConnectionStringFor(registry.FindRemote(environment)!.DatabaseName));
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand("delete from dotfoundry.job_queue_entry", connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Records what the gateway asks the provider and answers as a running container would.</summary>
    private sealed class FakeContainers : IEnvironmentContainers
    {
        private readonly Dictionary<string, ContainerState> _states = [];
        public List<string> Calls { get; } = [];

        public Uri AddressOf(string environment) => new($"http://{environment}.test/");

        public Task<Uri> StartAsync(ContainerSpec spec, CancellationToken cancellationToken = default)
        {
            Calls.Add($"start {spec.Environment}");
            _states[spec.Environment] = ContainerState.Running;
            return Task.FromResult(AddressOf(spec.Environment));
        }

        public Task StopAsync(string environment, CancellationToken cancellationToken = default)
        {
            Calls.Add($"stop {environment}");
            _states[environment] = ContainerState.Stopped;
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string environment, CancellationToken cancellationToken = default)
        {
            Calls.Add($"remove {environment}");
            _states.Remove(environment);
            return Task.CompletedTask;
        }

        public Task<ContainerState> StateAsync(string environment, CancellationToken cancellationToken = default)
            => Task.FromResult(_states.GetValueOrDefault(environment, ContainerState.Missing));
    }

    /// <summary>Every environment container answers its liveness check at once.</summary>
    private sealed class AliveClients : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Alive());

        private sealed class Alive : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    /// <summary>A Docker Engine API in memory: containers by name, with their inspect document.</summary>
    private sealed class FakeDocker : HttpMessageHandler
    {
        public Dictionary<string, JsonNode> Containers { get; } = [];
        public List<(string Name, JsonNode Body)> Created { get; } = [];
        public List<string> Calls { get; } = [];
        public string? MissingImage { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.PathAndQuery.TrimStart('/');
            Calls.Add($"{request.Method} {path}");
            var parts = request.RequestUri.AbsolutePath.Trim('/').Split('/');
            if (request.Method == HttpMethod.Post && path.StartsWith("images/create", StringComparison.Ordinal))
            {
                MissingImage = null;
                return Respond(HttpStatusCode.OK, "{}");
            }
            if (request.Method == HttpMethod.Post && parts is ["containers", "create"])
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
                if (MissingImage is not null && body["Image"]!.GetValue<string>() == MissingImage)
                    return Respond(HttpStatusCode.NotFound, """{"message":"No such image"}""");
                var name = Uri.UnescapeDataString(request.RequestUri.Query.Split("name=")[1]);
                Created.Add((name, body));
                Containers[name] = new JsonObject { ["Config"] = new JsonObject { ["Labels"] = body["Labels"]!.DeepClone() }, ["State"] = new JsonObject { ["Running"] = false } };
                return Respond(HttpStatusCode.Created, """{"Id":"1"}""");
            }
            if (parts.Length < 2 || parts[0] != "containers" || !Containers.TryGetValue(Uri.UnescapeDataString(parts[1]), out var container))
                return Respond(HttpStatusCode.NotFound, """{"message":"No such container"}""");
            var key = Uri.UnescapeDataString(parts[1]);
            switch (request.Method.Method, parts.Length > 2 ? parts[2] : null)
            {
                case ("GET", "json"):
                    return Respond(HttpStatusCode.OK, container.ToJsonString());
                case ("POST", "start"):
                    container["State"]!["Running"] = true;
                    return Respond(HttpStatusCode.NoContent, "");
                case ("POST", "stop"):
                    container["State"]!["Running"] = false;
                    return Respond(HttpStatusCode.NoContent, "");
                case ("DELETE", null):
                    Containers.Remove(key);
                    return Respond(HttpStatusCode.NoContent, "");
                default:
                    return Respond(HttpStatusCode.BadRequest, """{"message":"unexpected"}""");
            }
        }

        private static HttpResponseMessage Respond(HttpStatusCode status, string body)
            => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
