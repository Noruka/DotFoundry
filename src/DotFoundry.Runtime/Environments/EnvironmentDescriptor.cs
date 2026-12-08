using DotFoundry.ControlPlane;

namespace DotFoundry.Runtime.Environments;

/// <summary>
/// What identifies an environment for addresses, menus and membership, whether it is loaded in this process
/// (<see cref="EnvironmentRuntime"/>) or served by another one (<see cref="RemoteEnvironment"/>).
/// </summary>
public interface IEnvironmentDescriptor
{
    string Name { get; }
    string CustomerCode { get; }
    EnvironmentType Type { get; }
    bool IsControlPlane { get; }
}

/// <summary>
/// An active environment that this process does not load: on the main instance, one that runs in its own container; on
/// an environment's container, every other environment. Requests to it go through the gateway.
/// </summary>
public sealed record RemoteEnvironment(string Name, string CustomerCode, EnvironmentType Type, string DatabaseName, EnvironmentHosting Hosting,
    string? TierCode, bool IsAlwaysOn) : IEnvironmentDescriptor
{
    public bool IsControlPlane => false;

    public static RemoteEnvironment From(TenantEnvironment environment) => new(environment.Name, environment.CustomerCode, environment.Type,
        environment.DatabaseName, environment.Hosting, environment.TierCode, environment.IsAlwaysOn);
}
