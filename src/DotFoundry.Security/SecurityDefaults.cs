namespace DotFoundry.Security;

/// <summary>Nombres fijos del modelo de seguridad: el esquema, el rol y el conjunto de permisos del administrador.</summary>
public static class SecurityDefaults
{
    /// <summary>Esquema de PostgreSQL con usuarios, roles, conjuntos de permisos y clientes de OpenIddict.</summary>
    public const string Schema = "dotfoundry_security";

    /// <summary>Rol con el conjunto SUPER; el panel de trabajos y las pantallas de administración lo exigen.</summary>
    public const string AdministratorRole = "Administrator";

    /// <summary>
    /// Rol del sistema de los técnicos de la plataforma (26/11/2026): como el superadministrador (SUPER en todos los entornos
    /// y todo el centro de administración), salvo gestionar superadministradores y técnicos.
    /// </summary>
    public const string TechnicianRole = "Technician";

    /// <summary>
    /// Rol del sistema con el conjunto SUPER para asignarlo en una organización o en un entorno (26/11/2026): es el que
    /// reciben por defecto los propietarios en los entornos de su organización, y se les puede quitar.
    /// </summary>
    public const string SuperuserRole = "Superuser";

    /// <summary>Los roles que valen en toda la plataforma: no se asignan en una organización ni en un entorno (DF0356).</summary>
    public static readonly string[] PlatformRoles = [AdministratorRole, TechnicianRole, AnonymousRole];

    /// <summary>Los roles del personal de la plataforma, que entra en todos los entornos.</summary>
    public static readonly string[] StaffRoles = [AdministratorRole, TechnicianRole];

    /// <summary>
    /// Rol del sistema de los visitantes sin sesión de las páginas públicas (<c>[Page(Access = PageAccess.Public)]</c>).
    /// Nace sin conjuntos de permisos: el administrador le da los que quiera abrir al público.
    /// </summary>
    public const string AnonymousRole = "Anonymous";

    /// <summary>Conjunto de permisos que lo puede todo.</summary>
    public const string SuperPermissionSet = "SUPER";

    /// <summary>
    /// Conjunto que tiene todo usuario con sesión, sin asignarlo (15/10/2026): abrir «My
    /// settings» y cambiar su idioma y su región. Lo crea y lo mantiene el arranque; no se edita.
    /// </summary>
    public const string LoginPermissionSet = "LOGIN";

    /// <summary>Nombre de objeto que abarca todas las tablas o todas las páginas en una entrada de un conjunto.</summary>
    public const string AnyObject = "*";

    /// <summary>Claim con el id del cliente máquina a máquina que actúa (el <c>client_id</c> de OpenIddict).</summary>
    public const string ClientIdClaim = "dotfoundry:client_id";

    /// <summary>Ámbito de OpenIddict que da acceso a la API de la plataforma.</summary>
    public const string ApiScope = "dotfoundry";

    /// <summary>Directiva de autorización que exige el rol de administrador (cookie o token).</summary>
    public const string AdministratorPolicy = "DotFoundry.Administrator";

    /// <summary>Directiva de autorización para la API: un token de OpenIddict válido de un cliente M2M.</summary>
    public const string ApiPolicy = "DotFoundry.Api";

    /// <summary>
    /// Cookie de la sesión en el servidor de identidad (OpenIddict): la escribe la pantalla de inicio de sesión y la lee
    /// <c>/connect/authorize</c>. La sesión de la aplicación es otra, la cookie de Identity que pone el cliente OIDC.
    /// </summary>
    public const string SsoScheme = "DotFoundry.Sso";

    /// <summary>La web como cliente OpenID Connect de su propio servidor (código y PKCE).</summary>
    public const string OidcScheme = "DotFoundry.Oidc";

    /// <summary>Ámbitos de OpenID Connect que pide la web: perfil, correo y roles.</summary>
    public static readonly string[] UserScopes = ["openid", "profile", "email", "roles"];
}
