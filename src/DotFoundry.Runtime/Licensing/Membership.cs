using System.Security.Claims;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime.Licensing;

/// <summary>
/// Los claims con los que un proveedor de identidad externo (el Hub) dice a qué organizaciones pertenece una persona y qué
/// asientos ocupa (24/11/2026). Los escribe quien crea la cookie o valida el token; la plataforma solo los lee.
/// </summary>
public static class LicensingClaims
{
    /// <summary>Una organización de la persona: <c>id|rol</c> (<c>owner</c>, <c>admin</c> o <c>member</c>).</summary>
    public const string Organization = "dotfoundry:org";

    /// <summary>Un asiento que ocupa la persona: <c>organización|producto</c>.</summary>
    public const string License = "dotfoundry:license";

    /// <summary>Las organizaciones de una identidad con su rol.</summary>
    public static IEnumerable<(Guid Organization, string Role)> Organizations(ClaimsPrincipal principal)
    {
        foreach (var claim in principal.FindAll(Organization))
        {
            var parts = claim.Value.Split('|', 2);
            if (Guid.TryParse(parts[0], out var id))
                yield return (id, parts.Length > 1 ? parts[1] : "member");
        }
    }

    /// <summary>Si una identidad ocupa un asiento del producto en la organización (sin organización, en cualquiera).</summary>
    public static bool HasSeat(ClaimsPrincipal principal, string product, Guid? organization)
        => principal.FindAll(License).Any(c =>
        {
            var parts = c.Value.Split('|', 2);
            return parts.Length == 2 && string.Equals(parts[1], product, StringComparison.OrdinalIgnoreCase)
                && (organization is null || Guid.TryParse(parts[0], out var id) && id == organization);
        });
}

/// <summary>
/// Quién puede entrar en un entorno (24/11/2026). Sin proveedor externo, cualquiera con permisos (los conjuntos de
/// permisos deciden); con el Hub, solo los miembros de la organización del cliente del entorno.
/// </summary>
public interface IEnvironmentMembership
{
    /// <summary>Si la identidad puede trabajar en el entorno.</summary>
    bool IsMember(ClaimsPrincipal principal, EnvironmentRuntime environment);
}

/// <summary>Sin proveedor externo: todo el mundo es miembro de todos los entornos.</summary>
public sealed class OpenMembership : IEnvironmentMembership
{
    public bool IsMember(ClaimsPrincipal principal, EnvironmentRuntime environment) => true;
}
