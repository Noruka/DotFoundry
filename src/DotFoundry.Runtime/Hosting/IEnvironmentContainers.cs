using DotFoundry.ControlPlane;

namespace DotFoundry.Runtime.Hosting;

/// <summary>What the gateway needs to start a container for an environment.</summary>
public sealed record ContainerSpec(string Environment, string DatabaseName, EnvironmentTier? Tier);

/// <summary>A container's state as the provider sees it.</summary>
public enum ContainerState
{
    Missing,
    Stopped,
    Running,
}

/// <summary>
/// Starts, stops and removes the containers of the environments that run in their own container. One implementation per
/// provider (<see cref="ContainerProvider"/>); the gateway decides when.
/// </summary>
public interface IEnvironmentContainers
{
    /// <summary>
    /// Creates the container if it does not exist (or was created from another image), starts it and returns the address
    /// the gateway forwards to (<c>http://dotfoundry-env-production:8080/</c>).
    /// </summary>
    Task<Uri> StartAsync(ContainerSpec spec, CancellationToken cancellationToken = default);

    /// <summary>The address the environment's container answers on, whether it is running or not.</summary>
    Uri AddressOf(string environment);

    Task StopAsync(string environment, CancellationToken cancellationToken = default);

    /// <summary>Removes the container; nothing happens if it does not exist.</summary>
    Task RemoveAsync(string environment, CancellationToken cancellationToken = default);

    Task<ContainerState> StateAsync(string environment, CancellationToken cancellationToken = default);
}
