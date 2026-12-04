using System.Security.Claims;

namespace DotFoundry.Runtime.Security;

/// <summary>
/// Hace que lo que corre en un ámbito (un trabajo en segundo plano) actúe como un usuario concreto, con sus roles y sus
/// permisos (13/11/2026: los informes de la bandeja se ejecutan como quien los pidió). Lo implementa DotFoundry.Security; sin
/// seguridad registrada (pruebas) no cambia nada y se sigue adelante.
/// </summary>
public interface IUserImpersonation
{
    /// <summary>Fija la identidad del ámbito; false si el usuario ya no existe o no puede iniciar sesión.</summary>
    Task<bool> ImpersonateAsync(Guid userId, CancellationToken cancellationToken = default);
}

public sealed class NoUserImpersonation : IUserImpersonation
{
    public Task<bool> ImpersonateAsync(Guid userId, CancellationToken cancellationToken = default) => Task.FromResult(true);
}

/// <summary>
/// La identidad fijada para un ámbito sin petición ni circuito (un trabajo): la consulta primero el <c>ICurrentUser</c> de
/// la seguridad. Vacía, cada uno sigue con la suya.
/// </summary>
public sealed class ScopeIdentity
{
    public ClaimsPrincipal? Principal { get; set; }

    /// <summary>
    /// El ámbito es un proceso de la plataforma (03/12/2026, auditoría S-03): sin <see cref="Principal"/>, actúa el usuario
    /// del sistema. Lo marca <c>EnvironmentRuntime.CreateScope</c>; un ámbito sin marca, sin circuito ni petición, es anónimo
    /// (antes era el sistema, con todos los permisos).
    /// </summary>
    public bool IsSystem { get; set; }
}
