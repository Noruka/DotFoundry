using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Platform;

/// <summary>Shared helpers for the data sources and actions of the platform pages.</summary>
public static class PlatformErrors
{
    /// <summary>
    /// Whether the caller can enter the admin center (<see cref="IAdminCenterAccess"/>: with security on, platform staff
    /// and organization owners). Each source filters what they see inside with <see cref="AdminCenterScope"/>.
    /// </summary>
    public static bool Allowed(IAdminCenterAccess access, ICurrentUser user) => access.Scope(user).IsAllowed;

    /// <summary>
    /// Whether the caller manages the organization of the session's environment: an environment's extensions and security
    /// belong to platform staff and to that organization's owners.
    /// </summary>
    public static bool ManagesEnvironment(IAdminCenterAccess access, ICurrentUser user, EnvironmentRuntime environment)
        => access.Scope(user) is var scope && (scope.IsStaff || !environment.IsControlPlane && scope.Covers(environment.CustomerCode));

    /// <summary>
    /// Runs a platform service operation and turns its expected errors (a malformed package, a state that does not allow
    /// it, a schema that cannot be synchronized) into <see cref="PlatformException"/>, which the UI shows as a business error.
    /// </summary>
    public static async Task RunAsync(Func<Task> operation)
    {
        try
        {
            await operation();
        }
        catch (Exception ex) when (Expected(ex))
        {
            throw new PlatformException(ex.Message);
        }
    }

    /// <summary>Same as <see cref="RunAsync(Func{Task})"/>, with a result.</summary>
    public static async Task<TResult> RunAsync<TResult>(Func<Task<TResult>> operation)
    {
        try
        {
            return await operation();
        }
        catch (Exception ex) when (Expected(ex))
        {
            throw new PlatformException(ex.Message);
        }
    }

    private static bool Expected(Exception ex)
        => ex is InvalidOperationException or PackageFormatException or MetadataException or DestructiveSchemaChangeException or ArgumentException
                or Extensions.Gallery.PackageFeedException
            && ex is not PlatformException;
}
