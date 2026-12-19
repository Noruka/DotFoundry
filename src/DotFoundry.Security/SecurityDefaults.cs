namespace DotFoundry.Security;

/// <summary>Fixed names of the security model: the schema, and the administrator's role and permission set.</summary>
public static class SecurityDefaults
{
    /// <summary>PostgreSQL schema with users, roles, permission sets and OpenIddict clients.</summary>
    public const string Schema = "dotfoundry_security";

    /// <summary>Role with the SUPER set; the jobs dashboard and the administration screens require it.</summary>
    public const string AdministratorRole = "Administrator";

    /// <summary>
    /// System role of platform technicians: like the super administrator (SUPER in every environment and the whole
    /// admin center), except managing super administrators and technicians.
    /// </summary>
    public const string TechnicianRole = "Technician";

    /// <summary>
    /// System role with the SUPER set, to assign in an organization or an environment: owners get it by default in
    /// their organization's environments, and it can be removed.
    /// </summary>
    public const string SuperuserRole = "Superuser";

    /// <summary>
    /// The roles that apply across the whole platform: they are not assigned in an organization or environment
    /// (DF0356).
    /// </summary>
    public static readonly string[] PlatformRoles = [AdministratorRole, TechnicianRole, AnonymousRole];

    /// <summary>The platform staff roles, which get into every environment.</summary>
    public static readonly string[] StaffRoles = [AdministratorRole, TechnicianRole];

    /// <summary>
    /// System role of anonymous visitors of public pages (<c>[Page(Access = PageAccess.Public)]</c>).
    /// It starts with no permission sets: the administrator grants the ones to open to the public.
    /// </summary>
    public const string AnonymousRole = "Anonymous";

    /// <summary>Permission set that can do everything.</summary>
    public const string SuperPermissionSet = "SUPER";

    /// <summary>
    /// Set every signed-in user has without assignment: open "My settings" and change their language and region.
    /// Created and maintained at startup; not editable.
    /// </summary>
    public const string LoginPermissionSet = "LOGIN";

    /// <summary>Object name that covers all tables or all pages in a permission set entry.</summary>
    public const string AnyObject = "*";

    /// <summary>Claim with the id of the acting machine-to-machine client (the OpenIddict <c>client_id</c>).</summary>
    public const string ClientIdClaim = "dotfoundry:client_id";

    /// <summary>OpenIddict scope that grants access to the platform API.</summary>
    public const string ApiScope = "dotfoundry";

    /// <summary>Authorization policy that requires the administrator role (cookie or token).</summary>
    public const string AdministratorPolicy = "DotFoundry.Administrator";

    /// <summary>Authorization policy for the API: a valid OpenIddict token of an M2M client.</summary>
    public const string ApiPolicy = "DotFoundry.Api";

    /// <summary>
    /// Authorization policy for an environment's symbol feed: an M2M client, with its token or with HTTP Basic (client id
    /// and secret), which is what NuGet sends.
    /// </summary>
    public const string SymbolFeedPolicy = "DotFoundry.SymbolFeed";

    /// <summary>HTTP Basic with an M2M client's id and secret; only the symbol feed accepts it.</summary>
    public const string ClientBasicScheme = "DotFoundry.ClientBasic";

    /// <summary>
    /// Authorization policy for publishing from the developer's machine (<c>/{tenant}/{environment}/_dev</c>): a
    /// developer token of a super administrator, for that sandbox.
    /// </summary>
    public const string DeveloperPolicy = "DotFoundry.Developer";

    /// <summary>A developer token (<c>Authorization: Bearer dfdev_…</c>); only the publish endpoints accept it.</summary>
    public const string DeveloperTokenScheme = "DotFoundry.DeveloperToken";

    /// <summary>
    /// Identity server (OpenIddict) session cookie: written by the sign-in screen and read by
    /// <c>/connect/authorize</c>. The application session is a different one, the Identity cookie set by the OIDC client.
    /// </summary>
    public const string SsoScheme = "DotFoundry.Sso";

    /// <summary>The web app as an OpenID Connect client of its own server (code and PKCE).</summary>
    public const string OidcScheme = "DotFoundry.Oidc";

    /// <summary>OpenID Connect scopes the web app requests: profile, email and roles.</summary>
    public static readonly string[] UserScopes = ["openid", "profile", "email", "roles"];
}
