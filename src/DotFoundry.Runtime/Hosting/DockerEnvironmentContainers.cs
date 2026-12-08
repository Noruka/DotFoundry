using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace DotFoundry.Runtime.Hosting;

/// <summary>
/// Environment containers through the Docker Engine API, over the mounted socket or a socket proxy. The containers copy
/// the template container (by default this one): same image, environment variables, volumes and network, without its
/// labels, so the reverse proxy in front of the instance never routes public traffic to them. Each one gets the
/// environment it serves and the size of its tier.
/// </summary>
public sealed class DockerEnvironmentContainers : IEnvironmentContainers, IDisposable
{
    /// <summary>Label with the environment a container serves.</summary>
    public const string EnvironmentLabel = "dotfoundry.environment";

    /// <summary>Label with the image the container was created from, to recreate it when the instance is upgraded.</summary>
    public const string ImageLabel = "dotfoundry.image";

    private readonly DockerHostingOptions _options;
    private readonly ILogger<DockerEnvironmentContainers> _logger;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _templateGate = new(1, 1);
    private Template? _template;

    public DockerEnvironmentContainers(HostingOptions options, ILogger<DockerEnvironmentContainers> logger, HttpMessageHandler? handler = null)
    {
        _options = options.Docker;
        _logger = logger;
        _http = new HttpClient(handler ?? CreateHandler(_options.Endpoint), disposeHandler: true) { BaseAddress = BaseAddress(_options.Endpoint), Timeout = TimeSpan.FromMinutes(5) };
    }

    public void Dispose() => _http.Dispose();

    /// <summary>The container name of an environment.</summary>
    public string ContainerName(string environment) => _options.ContainerPrefix + environment;

    public async Task<Uri> StartAsync(ContainerSpec spec, CancellationToken cancellationToken = default)
    {
        var template = await TemplateAsync(cancellationToken);
        var name = ContainerName(spec.Environment);
        var existing = await InspectAsync(name, cancellationToken);
        if (existing is not null && existing["Config"]?["Labels"]?[ImageLabel]?.GetValue<string>() != template.Image)
        {
            _logger.LogInformation("Recreating the container of {Environment}: the instance image changed.", spec.Environment);
            await RemoveAsync(spec.Environment, cancellationToken);
            existing = null;
        }
        if (existing is null)
            await CreateAsync(spec, name, template, cancellationToken);
        using (var response = await _http.PostAsync($"containers/{Uri.EscapeDataString(name)}/start", null, cancellationToken))
        {
            if (response.StatusCode is not (HttpStatusCode.NoContent or HttpStatusCode.NotModified))
                throw await FailureAsync(response, $"start {name}", cancellationToken);
        }
        return AddressOf(spec.Environment);
    }

    public Uri AddressOf(string environment) => new($"http://{ContainerName(environment)}:{_options.Port.ToString(CultureInfo.InvariantCulture)}/");

    public async Task StopAsync(string environment, CancellationToken cancellationToken = default)
    {
        using var response = await _http.PostAsync($"containers/{Uri.EscapeDataString(ContainerName(environment))}/stop?t=30", null, cancellationToken);
        if (response.StatusCode is not (HttpStatusCode.NoContent or HttpStatusCode.NotModified or HttpStatusCode.NotFound))
            throw await FailureAsync(response, $"stop {ContainerName(environment)}", cancellationToken);
    }

    public async Task RemoveAsync(string environment, CancellationToken cancellationToken = default)
    {
        using var response = await _http.DeleteAsync($"containers/{Uri.EscapeDataString(ContainerName(environment))}?force=true", cancellationToken);
        if (response.StatusCode is not (HttpStatusCode.NoContent or HttpStatusCode.NotFound))
            throw await FailureAsync(response, $"remove {ContainerName(environment)}", cancellationToken);
    }

    public async Task<ContainerState> StateAsync(string environment, CancellationToken cancellationToken = default)
    {
        var container = await InspectAsync(ContainerName(environment), cancellationToken);
        if (container is null) return ContainerState.Missing;
        return container["State"]?["Running"]?.GetValue<bool>() == true ? ContainerState.Running : ContainerState.Stopped;
    }

    private async Task CreateAsync(ContainerSpec spec, string name, Template template, CancellationToken cancellationToken)
    {
        var body = CreateBody(spec, name, template);
        var path = $"containers/create?name={Uri.EscapeDataString(name)}";
        using (var response = await _http.PostAsJsonAsync(path, body, cancellationToken))
        {
            if (response.IsSuccessStatusCode)
                return;
            if (response.StatusCode != HttpStatusCode.NotFound)
                throw await FailureAsync(response, $"create {name}", cancellationToken);
        }
        // The image is not on this host yet (a configured registry image): pull it and try again.
        await PullAsync(template.Image, cancellationToken);
        using var retry = await _http.PostAsJsonAsync(path, body, cancellationToken);
        if (!retry.IsSuccessStatusCode)
            throw await FailureAsync(retry, $"create {name}", cancellationToken);
    }

    /// <summary>The create request: the template's settings plus what makes the container the worker of one environment.</summary>
    internal JsonObject CreateBody(ContainerSpec spec, string name, Template template)
    {
        var environment = new JsonArray();
        foreach (var variable in template.Environment)
        {
            var key = variable.Split('=', 2)[0];
            if (key is "HOSTNAME" || key.StartsWith("DotFoundry__Hosting__", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("DOTFOUNDRY__HOSTING__", StringComparison.OrdinalIgnoreCase))
                continue;
            if (spec.Tier is { MaxConnections: > 0 } && key.Equals("DotFoundry__EnvironmentMaxPoolSize", StringComparison.OrdinalIgnoreCase))
                continue;
            environment.Add(variable);
        }
        environment.Add($"DotFoundry__Hosting__Environment={spec.Environment}");
        environment.Add($"DotFoundry__Hosting__Database={spec.DatabaseName}");
        if (spec.Tier is { ParallelJobs: > 0 } jobs)
            environment.Add($"DotFoundry__Hosting__ParallelJobs={jobs.ParallelJobs.ToString(CultureInfo.InvariantCulture)}");
        if (spec.Tier is { MaxConnections: > 0 } pool)
            environment.Add($"DotFoundry__EnvironmentMaxPoolSize={pool.MaxConnections.ToString(CultureInfo.InvariantCulture)}");

        var hostConfig = new JsonObject
        {
            ["Binds"] = new JsonArray([.. template.Binds.Select(b => (JsonNode)JsonValue.Create(b)!)]),
            ["RestartPolicy"] = new JsonObject { ["Name"] = "unless-stopped" },
        };
        if (template.Network is { } network)
            hostConfig["NetworkMode"] = network;
        if (spec.Tier is { CpuCores: > 0 } cpu)
            hostConfig["NanoCpus"] = (long)(cpu.CpuCores * 1_000_000_000m);
        if (spec.Tier is { MemoryMb: > 0 } memory)
            hostConfig["Memory"] = memory.MemoryMb * 1024L * 1024L;

        var body = new JsonObject
        {
            ["Image"] = template.Image,
            ["Env"] = environment,
            ["Labels"] = new JsonObject { [EnvironmentLabel] = spec.Environment, [ImageLabel] = template.Image },
            ["HostConfig"] = hostConfig,
        };
        if (template.Network is { } joined)
            body["NetworkingConfig"] = new JsonObject
            {
                ["EndpointsConfig"] = new JsonObject { [joined] = new JsonObject { ["Aliases"] = new JsonArray(name) } },
            };
        return body;
    }

    /// <summary>What every environment container copies, read once from the template container.</summary>
    internal sealed record Template(string Image, IReadOnlyList<string> Environment, IReadOnlyList<string> Binds, string? Network);

    private async Task<Template> TemplateAsync(CancellationToken cancellationToken)
    {
        if (_template is not null) return _template;
        await _templateGate.WaitAsync(cancellationToken);
        try
        {
            if (_template is not null) return _template;
            var source = string.IsNullOrWhiteSpace(_options.Template) ? System.Environment.GetEnvironmentVariable("HOSTNAME") : _options.Template;
            var container = string.IsNullOrWhiteSpace(source) ? null : await InspectAsync(source, cancellationToken);
            if (container is null && string.IsNullOrWhiteSpace(_options.Image))
                throw new ContainerHostingException($"The Docker provider needs DotFoundry:Hosting:Docker:Image, or to run in a container it can inspect ('{source}' was not found). ({HostingErrors.NoImage})");
            var image = string.IsNullOrWhiteSpace(_options.Image) ? container!["Image"]!.GetValue<string>() : _options.Image.Trim();
            var environment = container?["Config"]?["Env"]?.AsArray().Select(v => v!.GetValue<string>()).ToList() ?? [];
            var binds = new List<string>();
            foreach (var mount in container?["Mounts"]?.AsArray() ?? [])
            {
                var type = mount?["Type"]?.GetValue<string>();
                var destination = mount?["Destination"]?.GetValue<string>();
                // The Docker socket stays with the gateway: a worker never starts containers.
                if (destination is null || destination.EndsWith("docker.sock", StringComparison.Ordinal)) continue;
                var mountSource = type == "volume" ? mount?["Name"]?.GetValue<string>() : mount?["Source"]?.GetValue<string>();
                if (mountSource is null || type is not ("volume" or "bind")) continue;
                binds.Add(mount?["RW"]?.GetValue<bool>() == false ? $"{mountSource}:{destination}:ro" : $"{mountSource}:{destination}");
            }
            var network = string.IsNullOrWhiteSpace(_options.Network)
                ? container?["NetworkSettings"]?["Networks"]?.AsObject().Select(n => n.Key).FirstOrDefault()
                : _options.Network.Trim();
            return _template = new Template(image, environment, binds, network);
        }
        finally
        {
            _templateGate.Release();
        }
    }

    private async Task<JsonNode?> InspectAsync(string container, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync($"containers/{Uri.EscapeDataString(container)}/json", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode)
            throw await FailureAsync(response, $"inspect {container}", cancellationToken);
        return await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken);
    }

    private async Task PullAsync(string image, CancellationToken cancellationToken)
    {
        var (name, tag) = SplitImage(image);
        _logger.LogInformation("Pulling image {Image} for environment containers.", image);
        using var response = await _http.PostAsync($"images/create?fromImage={Uri.EscapeDataString(name)}&tag={Uri.EscapeDataString(tag)}", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw await FailureAsync(response, $"pull {image}", cancellationToken);
        // The pull runs while the response streams; reading it to the end waits for it.
        await response.Content.ReadAsStringAsync(cancellationToken);
    }

    /// <summary><c>ghcr.io/org/image:1.2</c> to name and tag; a digest or no tag pulls as written or <c>latest</c>.</summary>
    internal static (string Name, string Tag) SplitImage(string image)
    {
        if (image.Contains('@')) return (image, string.Empty);
        var slash = image.LastIndexOf('/');
        var colon = image.LastIndexOf(':');
        return colon > slash ? (image[..colon], image[(colon + 1)..]) : (image, "latest");
    }

    private static async Task<ContainerHostingException> FailureAsync(HttpResponseMessage response, string what, CancellationToken cancellationToken)
    {
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            if (JsonNode.Parse(text)?["message"]?.GetValue<string>() is { } message) text = message;
        }
        catch (JsonException)
        {
        }
        return new ContainerHostingException($"Docker could not {what}: {(int)response.StatusCode} {text.Trim()} ({HostingErrors.StartFailed})");
    }

    private static Uri BaseAddress(string endpoint)
        => endpoint.StartsWith("unix://", StringComparison.Ordinal) ? new Uri("http://docker/")
            : new Uri(endpoint.Replace("tcp://", "http://", StringComparison.Ordinal).TrimEnd('/') + "/");

    private static HttpMessageHandler CreateHandler(string endpoint)
    {
        if (!endpoint.StartsWith("unix://", StringComparison.Ordinal))
            return new SocketsHttpHandler { UseProxy = false };
        var path = endpoint["unix://".Length..];
        return new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = async (_, cancellationToken) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
    }
}
