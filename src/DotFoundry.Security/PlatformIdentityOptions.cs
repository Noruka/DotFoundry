namespace DotFoundry.Security;

/// <summary>Where people and their organizations come from.</summary>
public enum IdentityMode
{
    /// <summary>
    /// Local users with ASP.NET Core Identity and OpenIddict; everything lives in the platform (the default).
    /// </summary>
    Local,
    /// <summary>
    /// Dynasoft Hub: sign-in, organizations, seats and licenses come from the Hub (project <c>DotFoundry.Hub</c>).
    /// Local users are shadows of the Hub's, with their roles and permission sets.
    /// </summary>
    Hub,
    /// <summary>
    /// Any OpenID Connect provider: Entra ID, Google, Keycloak… configured in <c>DotFoundry:Identity:Oidc</c>
    /// (<see cref="OidcIdentityOptions"/>). The provider only says who the person is; roles, permission sets and
    /// organizations stay in the platform, unless organizations are read from a claim. No licenses, as in
    /// <see cref="Local"/>.
    /// </summary>
    Oidc,
}

/// <summary>
/// Section <c>DotFoundry:Identity</c> (variable <c>DotFoundry__Identity__Mode</c>). In <see cref="IdentityMode.Local"/>
/// mode the platform depends on no external service; the other Hub options are read by <c>DotFoundry.Hub</c>.
/// </summary>
public sealed class PlatformIdentityOptions
{
    public const string Section = "DotFoundry:Identity";

    public IdentityMode Mode { get; set; } = IdentityMode.Local;

    /// <summary>The provider for <see cref="IdentityMode.Oidc"/> mode.</summary>
    public OidcIdentityOptions Oidc { get; set; } = new();

    /// <summary>
    /// Whether sign-in goes through an external provider (Hub or Oidc): no local passwords, "Switch account" is
    /// available, and signing out also signs out at the provider.
    /// </summary>
    public bool ExternalSignIn => Mode != IdentityMode.Local;

    /// <summary>
    /// Whether each person's organizations (and role in them) come from the provider: always with the Hub, and in Oidc
    /// mode only with <see cref="OidcClaimOptions.Organizations"/>. Membership then comes from the claims, and members,
    /// names and blocked state cannot be changed in the platform (DF0354).
    /// </summary>
    public bool ExternalOrganizations => Mode == IdentityMode.Hub
        || Mode == IdentityMode.Oidc && !string.IsNullOrWhiteSpace(Oidc.Claims.Organizations);

    /// <summary>Whether seats come from the license claims: only with the Hub.</summary>
    public bool ExternalSeats => Mode == IdentityMode.Hub;

    /// <summary>The provider's name in texts: the Hub or <see cref="OidcIdentityOptions.DisplayName"/>.</summary>
    public string ProviderName => Mode switch
    {
        IdentityMode.Hub => "Dynasoft Hub",
        IdentityMode.Oidc => string.IsNullOrWhiteSpace(Oidc.DisplayName) ? OidcIdentityOptions.DefaultDisplayName : Oidc.DisplayName,
        _ => string.Empty,
    };
}

/// <summary>Who can sign in for the first time in Oidc mode.</summary>
public enum OidcNewUsers
{
    /// <summary>Only people who already have a platform user: linked by email (the default).</summary>
    Existing,
    /// <summary>Also people who do not: a shadow user without roles is created.</summary>
    Create,
}

/// <summary>
/// Section <c>DotFoundry:Identity:Oidc</c>: the OpenID Connect provider for <see cref="IdentityMode.Oidc"/> mode.
/// </summary>
public sealed class OidcIdentityOptions
{
    public const string DefaultDisplayName = "Single sign-on";

    /// <summary>
    /// The provider's issuer; its configuration is read from <c>/.well-known/openid-configuration</c>. Required.
    /// </summary>
    public string? Authority { get; set; }

    /// <summary>The client id of the web application registered at the provider. Required.</summary>
    public string? ClientId { get; set; }

    /// <summary>
    /// The application secret (user-secrets locally, a secret variable in Coolify). Empty: public client with PKCE.
    /// </summary>
    public string? ClientSecret { get; set; }

    /// <summary>
    /// The scopes requested at sign-in; if empty, <see cref="DefaultScopes"/>. <c>openid</c> is always included.
    /// </summary>
    public string[] Scopes { get; set; } = [];

    /// <summary>
    /// The default scopes (a list in configuration would be appended to these, so they are not the initial value).
    /// </summary>
    public static readonly string[] DefaultScopes = ["openid", "profile", "email"];

    /// <summary>The provider's name on the sign-in screen and in messages.</summary>
    public string? DisplayName { get; set; }

    /// <summary>Who can sign in for the first time.</summary>
    public OidcNewUsers NewUsers { get; set; } = OidcNewUsers.Existing;

    /// <summary>If set, only emails from these domains are accepted (<c>company.com</c>).</summary>
    public string[] AllowedEmailDomains { get; set; } = [];

    /// <summary>
    /// Treats the email as verified even if the provider does not send <c>email_verified</c> (Entra ID does not).
    /// </summary>
    public bool TrustEmail { get; set; }

    /// <summary>
    /// Whether signing out also ends the provider session (when it publishes <c>end_session_endpoint</c>).
    /// </summary>
    public bool SignOutAtProvider { get; set; } = true;

    /// <summary>The names of the claims read from the <c>id_token</c>.</summary>
    public OidcClaimOptions Claims { get; set; } = new();
}

/// <summary>The provider claims read by Oidc mode.</summary>
public sealed class OidcClaimOptions
{
    /// <summary>The person's stable identifier (in Entra ID, <c>oid</c>).</summary>
    public string Subject { get; set; } = "sub";

    /// <summary>The email (in Entra ID, <c>preferred_username</c> or <c>email</c>).</summary>
    public string Email { get; set; } = "email";

    /// <summary>Whether the email is verified.</summary>
    public string EmailVerified { get; set; } = "email_verified";

    /// <summary>The display name.</summary>
    public string Name { get; set; } = "name";

    /// <summary>
    /// The claim with the organizations, one value per organization: <c>id</c> or <c>id|role</c>, where <c>id</c> is the
    /// organization's external id (<c>Customer.ExternalOrganizationId</c>) or its code and <c>role</c> is
    /// <c>owner</c>, <c>admin</c> or <c>member</c>. Empty: organizations are managed in the admin center.
    /// </summary>
    public string? Organizations { get; set; }
}
