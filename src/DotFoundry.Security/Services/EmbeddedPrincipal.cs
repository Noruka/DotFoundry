using System.Security.Claims;

namespace DotFoundry.Security.Services;

/// <summary>
/// The identity of a circuit opened with an embed link: that of the API client that requested the link (its id and
/// roles), set by the page when the link is redeemed. While it is set, <see cref="PrincipalCurrentUser"/> returns it and
/// <see cref="PrincipalPermissions"/> only allows reading, even if the client's roles grant more.
/// </summary>
public sealed class EmbeddedPrincipal
{
    /// <summary>The authentication type of the embedded identity.</summary>
    public const string AuthenticationType = "DotFoundryEmbed";

    public ClaimsPrincipal? Principal { get; private set; }

    /// <summary>
    /// Sets the client's identity: its id (claim <see cref="SecurityDefaults.ClientIdClaim"/>) and its roles.
    /// </summary>
    public void Use(string clientId, IEnumerable<string> roles)
    {
        var identity = new ClaimsIdentity(AuthenticationType, ClaimTypes.Name, ClaimTypes.Role);
        identity.AddClaim(new Claim(ClaimTypes.Name, clientId));
        identity.AddClaim(new Claim(SecurityDefaults.ClientIdClaim, clientId));
        foreach (var role in roles)
            identity.AddClaim(new Claim(ClaimTypes.Role, role));
        Principal = new ClaimsPrincipal(identity);
    }

    /// <summary>Whether the identity belongs to an embedded circuit.</summary>
    public static bool IsEmbedded(ClaimsPrincipal principal) => principal.Identity?.AuthenticationType == AuthenticationType;
}
