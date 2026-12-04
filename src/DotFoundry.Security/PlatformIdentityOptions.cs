namespace DotFoundry.Security;

/// <summary>De dónde salen las personas y sus organizaciones (24/11/2026).</summary>
public enum IdentityMode
{
    /// <summary>Usuarios locales con ASP.NET Core Identity y OpenIddict; todo vive en la plataforma (por defecto).</summary>
    Local,
    /// <summary>
    /// Dynasoft Hub: inicio de sesión, organizaciones, asientos y licencias los da el Hub (proyecto <c>DotFoundry.Hub</c>).
    /// Los usuarios locales quedan como sombra de los del Hub, con sus roles y conjuntos de permisos.
    /// </summary>
    Hub,
    /// <summary>
    /// Cualquier proveedor OpenID Connect (26/11/2026): Entra ID, Google, Keycloak… configurado en
    /// <c>DotFoundry:Identity:Oidc</c> (<see cref="OidcIdentityOptions"/>). El proveedor solo dice quién es la persona; roles,
    /// conjuntos de permisos y organizaciones siguen en la plataforma, salvo que se lean las organizaciones de un claim.
    /// Sin licencias, como en <see cref="Local"/>.
    /// </summary>
    Oidc,
}

/// <summary>
/// Sección <c>DotFoundry:Identity</c> (variable <c>DotFoundry__Identity__Mode</c>). En modo <see cref="IdentityMode.Local"/> la
/// plataforma no depende de ningún servicio externo; las demás opciones del Hub las lee <c>DotFoundry.Hub</c>.
/// </summary>
public sealed class PlatformIdentityOptions
{
    public const string Section = "DotFoundry:Identity";

    public IdentityMode Mode { get; set; } = IdentityMode.Local;

    /// <summary>El proveedor del modo <see cref="IdentityMode.Oidc"/>.</summary>
    public OidcIdentityOptions Oidc { get; set; } = new();

    /// <summary>
    /// Si se inicia sesión en un proveedor externo (Hub u Oidc): sin contraseñas locales, con «Switch account» y con la salida
    /// también en el proveedor.
    /// </summary>
    public bool ExternalSignIn => Mode != IdentityMode.Local;

    /// <summary>
    /// Si las organizaciones de cada persona (y su papel) las da el proveedor: siempre con el Hub, y en modo Oidc solo con
    /// <see cref="OidcClaimOptions.Organizations"/>. Entonces la pertenencia sale de los claims y los miembros, los nombres
    /// y los bloqueos no se cambian en la plataforma (DF0354).
    /// </summary>
    public bool ExternalOrganizations => Mode == IdentityMode.Hub
        || Mode == IdentityMode.Oidc && !string.IsNullOrWhiteSpace(Oidc.Claims.Organizations);

    /// <summary>Si los asientos salen de los claims de licencia: solo con el Hub.</summary>
    public bool ExternalSeats => Mode == IdentityMode.Hub;

    /// <summary>El nombre del proveedor en los textos: el Hub o el <see cref="OidcIdentityOptions.DisplayName"/>.</summary>
    public string ProviderName => Mode switch
    {
        IdentityMode.Hub => "Dynasoft Hub",
        IdentityMode.Oidc => string.IsNullOrWhiteSpace(Oidc.DisplayName) ? OidcIdentityOptions.DefaultDisplayName : Oidc.DisplayName,
        _ => string.Empty,
    };
}

/// <summary>Quién puede entrar la primera vez con el modo Oidc.</summary>
public enum OidcNewUsers
{
    /// <summary>Solo quien ya tiene usuario en la plataforma: se enlaza por su correo (por defecto).</summary>
    Existing,
    /// <summary>También quien no lo tiene: se crea su usuario sombra sin roles.</summary>
    Create,
}

/// <summary>Sección <c>DotFoundry:Identity:Oidc</c>: el proveedor OpenID Connect del modo <see cref="IdentityMode.Oidc"/> (26/11/2026).</summary>
public sealed class OidcIdentityOptions
{
    public const string DefaultDisplayName = "Single sign-on";

    /// <summary>El emisor del proveedor; su configuración se lee de <c>/.well-known/openid-configuration</c>. Obligatorio.</summary>
    public string? Authority { get; set; }

    /// <summary>El client id de la aplicación web dada de alta en el proveedor. Obligatorio.</summary>
    public string? ClientId { get; set; }

    /// <summary>El secreto de la aplicación (user-secrets en local, variable secreta en Coolify). Vacío: cliente público con PKCE.</summary>
    public string? ClientSecret { get; set; }

    /// <summary>Los ámbitos que se piden al iniciar sesión; vacío, <see cref="DefaultScopes"/>. <c>openid</c> va siempre.</summary>
    public string[] Scopes { get; set; } = [];

    /// <summary>Los ámbitos por defecto (una lista en la configuración se añadiría a estos, por eso no son el valor inicial).</summary>
    public static readonly string[] DefaultScopes = ["openid", "profile", "email"];

    /// <summary>El nombre del proveedor en la pantalla de inicio de sesión y en los mensajes.</summary>
    public string? DisplayName { get; set; }

    /// <summary>Quién puede entrar la primera vez.</summary>
    public OidcNewUsers NewUsers { get; set; } = OidcNewUsers.Existing;

    /// <summary>Si tiene valores, solo entran correos de esos dominios (<c>empresa.com</c>).</summary>
    public string[] AllowedEmailDomains { get; set; } = [];

    /// <summary>Da el correo por verificado aunque el proveedor no mande <c>email_verified</c> (Entra ID no lo manda).</summary>
    public bool TrustEmail { get; set; }

    /// <summary>Si al salir se cierra también la sesión del proveedor (cuando publica <c>end_session_endpoint</c>).</summary>
    public bool SignOutAtProvider { get; set; } = true;

    /// <summary>Los nombres de los claims que se leen del <c>id_token</c>.</summary>
    public OidcClaimOptions Claims { get; set; } = new();
}

/// <summary>Los claims del proveedor que lee el modo Oidc.</summary>
public sealed class OidcClaimOptions
{
    /// <summary>El identificador estable de la persona (en Entra ID, <c>oid</c>).</summary>
    public string Subject { get; set; } = "sub";

    /// <summary>El correo (en Entra ID, <c>preferred_username</c> o <c>email</c>).</summary>
    public string Email { get; set; } = "email";

    /// <summary>Si el correo está verificado.</summary>
    public string EmailVerified { get; set; } = "email_verified";

    /// <summary>El nombre que se muestra.</summary>
    public string Name { get; set; } = "name";

    /// <summary>
    /// El claim con las organizaciones, un valor por organización: <c>id</c> o <c>id|rol</c>, donde <c>id</c> es el id externo
    /// de la organización (<c>Customer.ExternalOrganizationId</c>) o su código y <c>rol</c> es <c>owner</c>, <c>admin</c> o
    /// <c>member</c>. Vacío: las organizaciones se gestionan en el centro de administración.
    /// </summary>
    public string? Organizations { get; set; }
}
