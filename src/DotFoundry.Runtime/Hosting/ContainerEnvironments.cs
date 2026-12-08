using System.Collections.Concurrent;
using DotFoundry.Runtime.Environments;
using Microsoft.Extensions.Logging;

namespace DotFoundry.Runtime.Hosting;

/// <summary>
/// The main instance's view of the environments that run in a container: where each one answers, whether it is running,
/// how many requests it is serving and when it last had one. A request takes a <see cref="Lease"/>, which starts the
/// container if it is stopped and waits until it answers; <see cref="ContainerSleeper"/> stops the idle ones.
/// </summary>
public sealed class ContainerEnvironments(IEnvironmentContainers containers, HostingOptions options, Quotas.QuotaState quotas, TimeProvider time,
    IHttpClientFactory? clients, ILogger<ContainerEnvironments> logger)
{
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Path every instance answers without touching the database (<c>MapDefaultEndpoints</c>).</summary>
    public const string AlivePath = "alive";

    /// <summary>A request in progress to an environment: dispose it when the response is complete.</summary>
    public sealed class Lease(Entry entry, TimeProvider time) : IDisposable
    {
        private int _disposed;

        public Uri Address => entry.Address!;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
            entry.LastActivity = time.GetUtcNow();
            Interlocked.Decrement(ref entry.InFlight);
        }
    }

    /// <summary>The state of one environment's container.</summary>
    public sealed class Entry
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal int InFlight;

        public Uri? Address { get; internal set; }
        public bool Running { get; internal set; }
        public DateTimeOffset LastActivity { get; internal set; }
        public int Requests => Volatile.Read(ref InFlight);
    }

    /// <summary>The known state of an environment's container, or null if this instance has not touched it yet.</summary>
    public Entry? Find(string environment) => _entries.GetValueOrDefault(environment);

    /// <summary>
    /// Counts a request to the environment, starting its container first if needed. Throws
    /// <see cref="TimeoutException"/> (DF0442) if it does not answer within <see cref="HostingOptions.StartTimeout"/>.
    /// </summary>
    public async Task<Lease> AcquireAsync(RemoteEnvironment environment, CancellationToken cancellationToken)
    {
        var entry = _entries.GetOrAdd(environment.Name, _ => new Entry());
        Interlocked.Increment(ref entry.InFlight);
        entry.LastActivity = time.GetUtcNow();
        try
        {
            if (!entry.Running)
                await StartAsync(environment, entry, cancellationToken);
            return new Lease(entry, time);
        }
        catch
        {
            Interlocked.Decrement(ref entry.InFlight);
            throw;
        }
    }

    /// <summary>Starts the environment's container (if it is not running) and waits until it answers.</summary>
    public Task EnsureStartedAsync(RemoteEnvironment environment, CancellationToken cancellationToken)
    {
        var entry = _entries.GetOrAdd(environment.Name, _ => new Entry { LastActivity = time.GetUtcNow() });
        return entry.Running ? Task.CompletedTask : StartAsync(environment, entry, cancellationToken);
    }

    private async Task StartAsync(RemoteEnvironment environment, Entry entry, CancellationToken cancellationToken)
    {
        await entry.Gate.WaitAsync(cancellationToken);
        try
        {
            if (entry.Running) return;
            logger.LogInformation("Starting the container of environment {Environment}.", environment.Name);
            entry.Address = await containers.StartAsync(new ContainerSpec(environment.Name, environment.DatabaseName, quotas.Tier(environment.TierCode)), cancellationToken);
            await WaitUntilAliveAsync(environment.Name, entry.Address, cancellationToken);
            entry.Running = true;
            entry.LastActivity = time.GetUtcNow();
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    private async Task WaitUntilAliveAsync(string environment, Uri address, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.StartTimeout);
        using var http = clients?.CreateClient(nameof(ContainerEnvironments)) ?? new HttpClient();
        http.Timeout = TimeSpan.FromSeconds(5);
        while (true)
        {
            try
            {
                using var response = await http.GetAsync(new Uri(address, AlivePath), timeout.Token);
                if (response.IsSuccessStatusCode) return;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !timeout.IsCancellationRequested)
            {
            }
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), time, timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"Environment {environment} did not start within {options.StartTimeout.TotalSeconds:0} seconds. ({HostingErrors.NotReady})");
            }
        }
    }

    /// <summary>Stops the environment's container unless a request arrived meanwhile.</summary>
    public async Task<bool> StopIfIdleAsync(string environment, DateTimeOffset idleSince, CancellationToken cancellationToken)
    {
        if (_entries.GetValueOrDefault(environment) is not { } entry) return false;
        await entry.Gate.WaitAsync(cancellationToken);
        try
        {
            if (!entry.Running || entry.Requests > 0 || entry.LastActivity > idleSince) return false;
            entry.Running = false;
            logger.LogInformation("Stopping the container of environment {Environment}: idle since {Since}.", environment, entry.LastActivity);
            await containers.StopAsync(environment, cancellationToken);
            return true;
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    /// <summary>Records what the provider reports at startup, so a running container counts as running.</summary>
    public void Observe(string environment, ContainerState state, Uri? address = null)
    {
        var entry = _entries.GetOrAdd(environment, _ => new Entry { LastActivity = time.GetUtcNow() });
        entry.Running = state == ContainerState.Running && address is not null;
        if (address is not null) entry.Address = address;
    }

    /// <summary>Removes the container (the environment was deleted or moved back to the main instance).</summary>
    public async Task RemoveAsync(string environment, CancellationToken cancellationToken)
    {
        if (_entries.TryRemove(environment, out var entry))
            entry.Running = false;
        await containers.RemoveAsync(environment, cancellationToken);
    }

    /// <summary>Minutes without requests before the environment is stopped: its plan's, or the instance's.</summary>
    public int IdleMinutes(RemoteEnvironment environment)
        => quotas.PlanOf(environment.CustomerCode) is { IdleMinutes: > 0 } plan ? plan.IdleMinutes : Math.Max(1, options.IdleMinutes);

    internal IEnumerable<(string Name, Entry Entry)> Entries => _entries.Select(e => (e.Key, e.Value));

    /// <summary>Whether the environment's container is running and how many requests it is serving, as this instance sees it.</summary>
    public (bool Running, int Requests) StatusOf(string environment)
        => _entries.GetValueOrDefault(environment) is { Running: true } entry ? (true, entry.Requests) : (false, 0);
}
