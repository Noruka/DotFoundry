using System.Security.Claims;

namespace DotFoundry.Security.Services;

/// <summary>
/// La identidad de un circuito abierto con un enlace incrustado (13/11/2026): la del cliente de la API que pidió el enlace
/// (su id y sus roles), fijada por la página al canjear el enlace. Mientras la haya, <see cref="PrincipalCurrentUser"/> la
/// devuelve y <see cref="PrincipalPermissions"/> solo deja leer, aunque los roles del cliente den más.
/// </summary>
public sealed class EmbeddedPrincipal
{
    /// <summary>El tipo de autenticación de la identidad incrustada.</summary>
    public const string AuthenticationType = "DotFoundryEmbed";

    public ClaimsPrincipal? Principal { get; private set; }

    /// <summary>Fija la identidad del cliente: su id (claim <see cref="SecurityDefaults.ClientIdClaim"/>) y sus roles.</summary>
    public void Use(string clientId, IEnumerable<string> roles)
    {
        var identity = new ClaimsIdentity(AuthenticationType, ClaimTypes.Name, ClaimTypes.Role);
        identity.AddClaim(new Claim(ClaimTypes.Name, clientId));
        identity.AddClaim(new Claim(SecurityDefaults.ClientIdClaim, clientId));
        foreach (var role in roles)
            identity.AddClaim(new Claim(ClaimTypes.Role, role));
        Principal = new ClaimsPrincipal(identity);
    }

    /// <summary>Si la identidad es la de un circuito incrustado.</summary>
    public static bool IsEmbedded(ClaimsPrincipal principal) => principal.Identity?.AuthenticationType == AuthenticationType;
}
