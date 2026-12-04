using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Platform;

/// <summary>Lo común de los orígenes y las acciones de las páginas de la plataforma (15/10/2026).</summary>
public static class PlatformErrors
{
    /// <summary>
    /// Si quien actúa entra en el centro de administración (<see cref="IAdminCenterAccess"/>: con seguridad, el personal de la
    /// plataforma y los propietarios de organización). Lo que ve dentro lo filtra cada origen con <see cref="AdminCenterScope"/>.
    /// </summary>
    public static bool Allowed(IAdminCenterAccess access, ICurrentUser user) => access.Scope(user).IsAllowed;

    /// <summary>
    /// Si quien actúa administra la organización del entorno de la sesión (26/11/2026): las extensiones y la seguridad del
    /// entorno son del personal de la plataforma y de los propietarios de esa organización.
    /// </summary>
    public static bool ManagesEnvironment(IAdminCenterAccess access, ICurrentUser user, EnvironmentRuntime environment)
        => access.Scope(user) is var scope && (scope.IsStaff || !environment.IsControlPlane && scope.Covers(environment.CustomerCode));

    /// <summary>
    /// Ejecuta una operación de un servicio de la plataforma y convierte sus errores esperables (un paquete mal formado, un
    /// estado que no lo permite, un esquema que no se puede sincronizar) en <see cref="PlatformException"/>, que la UI
    /// muestra como un error de negocio.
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

    /// <summary>Como <see cref="RunAsync(Func{Task})"/>, con resultado.</summary>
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
