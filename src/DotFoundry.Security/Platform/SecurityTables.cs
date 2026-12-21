using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Runtime.RoleCenters;
using DotFoundry.Security.Model;
using DotFoundry.Tables;

// The security screens are pages of a system extension: their tables are virtual, on top of ASP.NET Core Identity and
// OpenIddict, which live in the control plane for the whole platform. They load in every environment.
[assembly: DotFoundry.Extensions.Extension(DotFoundry.Security.Platform.SecurityExtension.Id, Name = "DotFoundry Security", Schema = DotFoundry.Security.SecurityDefaults.Schema)]

namespace DotFoundry.Security.Platform;

public static class SecurityExtension
{
    public const string Id = "dotfoundry.security";
}

/// <summary>
/// A user as seen from an environment (the members of the environment's organization, with their roles there). No
/// <c>[Key]</c>: its SystemId is the user's id.
/// </summary>
[Table("user", Type = TableType.Virtual), Caption("User")]
public class PlatformUser : TableEntity
{
    [MaxLength(256), Field("email"), Caption("E-mail")]
    public string Email { get; set; } = string.Empty;

    [MaxLength(100), Field("display_name"), Caption("Full name")]
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// The code the user appears with in records (<c>%me</c> in filters); if empty, one is proposed from the email.
    /// </summary>
    [MaxLength(50), Field("user_code"), Caption("User code")]
    public string? UserCode { get; set; }

    /// <summary>Write-only: saving it sets the user's password; it is never read.</summary>
    [MaxLength(128), Field("password"), Caption("Password")]
    public string? Password { get; set; }

    /// <summary>With external sign-in (Oidc) there are no passwords: the card hides the field.</summary>
    [Field("signs_in_externally"), Caption("Signs in with the provider")]
    public bool SignsInExternally { get; set; }

    /// <summary>A blocked user cannot sign in and their session stops being valid.</summary>
    [Field("locked"), Caption("Locked")]
    public bool Locked { get; set; }

    /// <summary>The profile (Role Center) the user gets in this environment; if empty, the default profile.</summary>
    [MaxLength(30), Field("profile_code"), Caption("Profile")]
    [TableRelation<Profile>(DisplayField = nameof(Profile.Caption))]
    public string? ProfileCode { get; set; }

    [MaxLength(10), Field("language"), Caption("Language")]
    [TableRelation<PlatformLanguage>(DisplayField = nameof(PlatformLanguage.Name))]
    public string? Language { get; set; }

    [MaxLength(10), Field("region"), Caption("Region")]
    [TableRelation<PlatformRegion>(DisplayField = nameof(PlatformRegion.Name))]
    public string? Region { get; set; }

    /// <summary>
    /// The user's roles in this environment (platform, organization and environment roles); changed in the card's roles
    /// subpage.
    /// </summary>
    [Field("roles"), Caption("Roles")]
    public string Roles { get; set; } = string.Empty;

    /// <summary>The user's role in the environment's organization.</summary>
    [Field("organization_role"), Caption("Organization role")]
    public DotFoundry.ControlPlane.OrganizationRole OrganizationRole { get; set; }

    /// <summary>
    /// Whether the user is a member of the environment's organization; the others (platform staff) are listed because
    /// they have entered the environment.
    /// </summary>
    [Field("is_member"), Caption("Member")]
    public bool IsMember { get; set; }
}

/// <summary>Where a role assigned from an environment applies.</summary>
public enum RoleScope
{
    /// <summary>Only in this environment.</summary>
    Environment,

    /// <summary>In every environment of the organization.</summary>
    Organization,
}

/// <summary>A user's role in the environment or in their whole organization.</summary>
[Table("user_role", Type = TableType.Virtual), Caption("User Role")]
public class PlatformUserRole : TableEntity
{
    [Key, Field("user_id"), Caption("User")]
    [TableRelation<PlatformUser>(nameof(SystemId), DisplayField = nameof(PlatformUser.Email))]
    public Guid UserId { get; set; }

    [Key, MaxLength(256), Field("role_name"), Caption("Role")]
    [TableRelation<PlatformRole>(DisplayField = nameof(PlatformRole.Description))]
    public string RoleName { get; set; } = string.Empty;

    [Key, Field("scope"), Caption("Applies to")]
    public RoleScope Scope { get; set; }
}

/// <summary>A role: groups permission sets and is assigned to users and API clients.</summary>
[Table("role", Type = TableType.Virtual), Caption("Role")]
public class PlatformRole : TableEntity
{
    [Key, MaxLength(256), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(250), Field("description"), Caption("Description")]
    public string? Description { get; set; }

    /// <summary>Administrator and Anonymous: cannot be deleted or renamed.</summary>
    [Field("is_system"), Caption("System")]
    public bool IsSystem { get; set; }

    /// <summary>
    /// The organization that owns the role; if empty, a role shared across the platform that only platform staff can
    /// change.
    /// </summary>
    [MaxLength(40), Field("customer_code"), Caption("Organization")]
    public string? CustomerCode { get; set; }

    [Field("users"), Caption("Users")]
    public int Users { get; set; }

    [Field("clients"), Caption("API clients")]
    public int Clients { get; set; }

    [Field("permission_sets"), Caption("Permission sets")]
    public string PermissionSets { get; set; } = string.Empty;
}

/// <summary>A permission set of a role.</summary>
[Table("role_permission_set", Type = TableType.Virtual), Caption("Role Permission Set")]
public class PlatformRolePermissionSet : TableEntity
{
    [Key, MaxLength(256), Field("role_name"), Caption("Role")]
    [TableRelation<PlatformRole>]
    public string RoleName { get; set; } = string.Empty;

    [Key, MaxLength(20), Field("permission_set_code"), Caption("Permission set")]
    [TableRelation<PlatformPermissionSet>(DisplayField = nameof(PlatformPermissionSet.Name))]
    public string PermissionSetCode { get; set; } = string.Empty;
}

/// <summary>A permission set.</summary>
[Table("permission_set", Type = TableType.Virtual), Caption("Permission Set")]
public class PlatformPermissionSet : TableEntity
{
    [Key, MaxLength(20), Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>SUPER, LOGIN and the sets extensions declare in code: read-only.</summary>
    [Field("is_system"), Caption("System")]
    public bool IsSystem { get; set; }

    /// <summary>The organization that owns the set; if empty, shared across the platform.</summary>
    [MaxLength(40), Field("customer_code"), Caption("Organization")]
    public string? CustomerCode { get; set; }

    [Field("entries"), Caption("Lines")]
    public int Entries { get; set; }
}

/// <summary>A permission set line: an object (or <c>*</c>, all of its type) and its permissions.</summary>
[Table("permission_entry", Type = TableType.Virtual), Caption("Permission")]
public class PlatformPermissionEntry : TableEntity, ITableRelations<PlatformPermissionEntry>
{
    public static void Relations(RelationBuilder<PlatformPermissionEntry> r)
        => r.Field(x => x.ObjectName).To<PlatformObject>(o => o.ObjectName).Where((x, o) => o.ObjectType == x.ObjectType)
            .Display(o => o.Caption).ShowKey(false);

    [Key, MaxLength(20), Field("set_code"), Caption("Permission set")]
    [TableRelation<PlatformPermissionSet>]
    public string SetCode { get; set; } = string.Empty;

    [Key, Field("object_type"), Caption("Object type")]
    public PermissionObjectType ObjectType { get; set; }

    /// <summary>The table (<c>schema.table</c>) or page (full type name), or <c>*</c> for all of its type.</summary>
    [Key, MaxLength(300), Field("object_name"), Caption("Object")]
    public string ObjectName { get; set; } = string.Empty;

    [Field("read"), Caption("Read")]
    public bool Read { get; set; }

    [Field("insert"), Caption("Insert")]
    public bool Insert { get; set; }

    [Field("modify"), Caption("Modify")]
    public bool Modify { get; set; }

    [Field("delete"), Caption("Delete")]
    public bool Delete { get; set; }

    [Field("execute"), Caption("Execute")]
    public bool Execute { get; set; }

    /// <summary>Indirect permissions on the table: only for the code that declares them.</summary>
    [Field("indirect"), Caption("Indirect")]
    public TablePermission Indirect { get; set; }

    /// <summary>Whether the set is a system set (its lines cannot be changed).</summary>
    [Field("system_set"), Caption("System")]
    public bool SystemSet { get; set; }
}

/// <summary>The tables and pages installed in the environment, to choose a permission's object.</summary>
[Table("object", Type = TableType.Virtual), Caption("Object")]
public class PlatformObject : TableEntity
{
    [Key, Field("object_type"), Caption("Object type")]
    public PermissionObjectType ObjectType { get; set; }

    [Key, MaxLength(300), Field("object_name"), Caption("Object")]
    public string ObjectName { get; set; } = string.Empty;

    [MaxLength(250), Field("caption"), Caption("Caption")]
    public string Caption { get; set; } = string.Empty;

    [MaxLength(200), Field("extension_name"), Caption("Extension")]
    public string ExtensionName { get; set; } = string.Empty;
}

/// <summary>
/// An API client (machine-to-machine, <c>client_credentials</c>). No <c>[Key]</c>: its SystemId is the OpenIddict
/// application's.
/// </summary>
[Table("api_client", Type = TableType.Virtual), Caption("API Client")]
public class PlatformApiClient : TableEntity
{
    [MaxLength(100), Field("display_name"), Caption("Name")]
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Generated by the platform when the client is created.</summary>
    [MaxLength(100), Field("client_id"), Caption("Client ID")]
    public string ClientId { get; set; } = string.Empty;

    /// <summary>
    /// Only has a value right after the client is created or a new secret is requested: OpenIddict stores the hash.
    /// </summary>
    [MaxLength(100), Field("secret"), Caption("Client secret")]
    public string? Secret { get; set; }

    /// <summary>
    /// The client's organization: it only gets into its environments. If empty, a platform client (platform staff
    /// only).
    /// </summary>
    [MaxLength(40), Field("customer_code"), Caption("Organization")]
    [TableRelation<DotFoundry.Runtime.Platform.PlatformCustomer>(DisplayField = nameof(DotFoundry.Runtime.Platform.PlatformCustomer.Name))]
    public string? CustomerCode { get; set; }

    /// <summary>
    /// The environments it is limited to (<c>customer/environment</c>, comma-separated); if empty, all (its
    /// organization's, if any).
    /// </summary>
    [Field("environments"), Caption("Environments")]
    public string Environments { get; set; } = string.Empty;

    [Field("roles"), Caption("Roles")]
    public string Roles { get; set; } = string.Empty;

    [Field("active_credentials"), Caption("Active credentials")]
    public int ActiveCredentials { get; set; }

    /// <summary>An active credential expires within two weeks.</summary>
    [Field("expiring_soon"), Caption("Expiring soon")]
    public bool ExpiringSoon { get; set; }
}

/// <summary>Whether a credential of an API client still gets tokens.</summary>
public enum ApiCredentialStatus
{
    Active,

    /// <summary>Active, but it expires within two weeks.</summary>
    ExpiringSoon,

    Expired,
    Revoked,
}

/// <summary>
/// A credential of an API client: one secret with its own expiry and revocation. No <c>[Key]</c>: its SystemId is the
/// credential's id.
/// </summary>
[Table("api_client_credential", Type = TableType.Virtual), Caption("API Client Credential")]
public class PlatformApiClientCredential : TableEntity
{
    [Field("client_id"), Caption("API client")]
    [TableRelation<PlatformApiClient>(nameof(SystemId), DisplayField = nameof(PlatformApiClient.DisplayName))]
    public Guid ClientId { get; set; }

    [MaxLength(100), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [Field("status"), Caption("Status")]
    public ApiCredentialStatus Status { get; set; }

    [Field("created_at"), Caption("Created")]
    public DateTimeOffset CreatedAt { get; set; }

    [MaxLength(256), Field("created_by"), Caption("Created by")]
    public string? CreatedBy { get; set; }

    [Field("expires_at"), Caption("Expires")]
    public DateTimeOffset? ExpiresAt { get; set; }

    [Field("last_used_at"), Caption("Last used")]
    public DateTimeOffset? LastUsedAt { get; set; }

    [Field("revoked_at"), Caption("Revoked")]
    public DateTimeOffset? RevokedAt { get; set; }
}

/// <summary>A role of an API client.</summary>
[Table("api_client_role", Type = TableType.Virtual), Caption("API Client Role")]
public class PlatformApiClientRole : TableEntity
{
    [Key, Field("client_id"), Caption("API client")]
    [TableRelation<PlatformApiClient>(nameof(SystemId), DisplayField = nameof(PlatformApiClient.DisplayName))]
    public Guid ClientId { get; set; }

    [Key, MaxLength(256), Field("role_name"), Caption("Role")]
    [TableRelation<PlatformRole>(DisplayField = nameof(PlatformRole.Description))]
    public string RoleName { get; set; } = string.Empty;
}

/// <summary>
/// A member of an organization in the admin center, by email: adding one that does not exist creates the user. When
/// organizations come from the identity provider, the rows are its copy and cannot be changed here.
/// </summary>
[Table("organization_member", Type = TableType.Virtual), Caption("Organization Member")]
public class OrganizationMember : TableEntity
{
    [Key, MaxLength(40), Field("customer_code"), Caption("Organization")]
    [TableRelation<DotFoundry.Runtime.Platform.PlatformCustomer>(DisplayField = nameof(DotFoundry.Runtime.Platform.PlatformCustomer.Name))]
    public string CustomerCode { get; set; } = string.Empty;

    [Key, MaxLength(256), Field("email"), Caption("E-mail")]
    public string Email { get; set; } = string.Empty;

    [MaxLength(100), Field("display_name"), Caption("Full name")]
    public string DisplayName { get; set; } = string.Empty;

    [Field("role"), Caption("Role")]
    public DotFoundry.ControlPlane.OrganizationRole Role { get; set; }

    [Field("source"), Caption("Source")]
    public DotFoundry.ControlPlane.MemberSource Source { get; set; }

    /// <summary>Only for a new user: their password. Write-only.</summary>
    [MaxLength(128), Field("password"), Caption("Password")]
    public string? Password { get; set; }

    /// <summary>With external sign-in (Oidc) there are no passwords: the card hides the field.</summary>
    [Field("signs_in_externally"), Caption("Signs in with the provider")]
    public bool SignsInExternally { get; set; }

    [Field("user_id"), Caption("User ID")]
    public Guid UserId { get; set; }
}

/// <summary>
/// A platform user in the admin center, with their platform roles and organizations. Platform staff only. No
/// <c>[Key]</c>: its SystemId is the user's id.
/// </summary>
[Table("platform_user", Type = TableType.Virtual), Caption("Platform User")]
public class CenterUser : TableEntity
{
    [MaxLength(256), Field("email"), Caption("E-mail")]
    public string Email { get; set; } = string.Empty;

    [MaxLength(100), Field("display_name"), Caption("Full name")]
    public string DisplayName { get; set; } = string.Empty;

    [MaxLength(50), Field("user_code"), Caption("User code")]
    public string? UserCode { get; set; }

    [MaxLength(128), Field("password"), Caption("Password")]
    public string? Password { get; set; }

    /// <summary>With external sign-in (Oidc) there are no passwords: the card hides the field.</summary>
    [Field("signs_in_externally"), Caption("Signs in with the provider")]
    public bool SignsInExternally { get; set; }

    [Field("locked"), Caption("Locked")]
    public bool Locked { get; set; }

    /// <summary>The roles that apply across the whole platform (Administrator, Technician…).</summary>
    [Field("platform_roles"), Caption("Platform roles")]
    public string PlatformRoles { get; set; } = string.Empty;

    [Field("organizations"), Caption("Organizations")]
    public string Organizations { get; set; } = string.Empty;

    /// <summary>
    /// Linked to an identity at the external provider (Oidc mode): it is that identity's shadow user.
    /// </summary>
    [Field("external"), Caption("External sign-in")]
    public bool External { get; set; }
}

/// <summary>A user's platform role (applies everywhere).</summary>
[Table("platform_user_role", Type = TableType.Virtual), Caption("Platform Role")]
public class CenterUserRole : TableEntity
{
    [Key, Field("user_id"), Caption("User")]
    [TableRelation<CenterUser>(nameof(SystemId), DisplayField = nameof(CenterUser.Email))]
    public Guid UserId { get; set; }

    [Key, MaxLength(256), Field("role_name"), Caption("Role")]
    [TableRelation<PlatformRole>(DisplayField = nameof(PlatformRole.Description))]
    public string RoleName { get; set; } = string.Empty;
}

/// <summary>A UI language.</summary>
[Table("language", Type = TableType.Virtual), Caption("Language")]
public class PlatformLanguage : TableEntity
{
    [Key, MaxLength(10), Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;
}

/// <summary>A region: the format of dates, numbers and currency.</summary>
[Table("region", Type = TableType.Virtual), Caption("Region")]
public class PlatformRegion : TableEntity
{
    [Key, MaxLength(10), Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;
}

/// <summary>The code "Turn on two-step verification" asks for: the first one the newly configured app shows.</summary>
[Table("two_step_code", Type = TableType.Virtual), Caption("Turn on two-step verification")]
public class TwoStepCode : TableEntity
{
    [MaxLength(6), Field("code"), Caption("Code from the app")]
    public string Code { get; set; } = string.Empty;
}

/// <summary>
/// The "My settings" of whoever opens it: their profile, language and region. A single row, the current user's; any signed-in
/// user can open it (LOGIN permission set).
/// </summary>
[Table("user_settings", Type = TableType.Virtual), Caption("My Settings")]
public class UserSettings : SetupTable, IValidations<UserSettings>
{
    [MaxLength(256), Field("user_name"), Caption("User")]
    public string UserName { get; set; } = string.Empty;

    /// <summary>
    /// The user's profile (Role Center) in this environment, the same one the administrator sets on the user card.
    /// Empty: the default profile.
    /// </summary>
    [MaxLength(30), Field("profile_code"), Caption("Profile")]
    [TableRelation<Profile>(DisplayField = nameof(Profile.Caption))]
    public string? ProfileCode { get; set; }

    /// <summary>Whether the session is in an environment, which has profiles (the admin center has none).</summary>
    [Field("has_profiles"), Caption("Has profiles")]
    public bool HasProfiles { get; set; }

    /// <summary>Empty: the browser's language.</summary>
    [MaxLength(10), Field("language"), Caption("Language")]
    [TableRelation<PlatformLanguage>(DisplayField = nameof(PlatformLanguage.Name))]
    public string? Language { get; set; }

    /// <summary>Empty: the language's region.</summary>
    [MaxLength(10), Field("region"), Caption("Region")]
    [TableRelation<PlatformRegion>(DisplayField = nameof(PlatformRegion.Name))]
    public string? Region { get; set; }

    /// <summary>Empty: the browser's. Splits days and months in charts and per-period KPIs.</summary>
    [MaxLength(64), Field("time_zone"), Caption("Time zone")]
    [TableRelation<DotFoundry.Runtime.Platform.PlatformTimeZone>(DisplayField = nameof(DotFoundry.Runtime.Platform.PlatformTimeZone.Name))]
    public string? TimeZone { get; set; }

    /// <summary>A date and an amount in the chosen region, to preview the format.</summary>
    [Field("example"), Caption("Example")]
    public string Example { get; set; } = string.Empty;

    /// <summary>Whether sign-in asks for the authenticator app code.</summary>
    [Field("two_step_verification"), Caption("Two-step verification")]
    public bool TwoStepVerification { get; set; }

    /// <summary>How many passkeys the user has (My passkeys).</summary>
    [Field("passkeys"), Caption("Passkeys")]
    public int Passkeys { get; set; }

    /// <summary>Whether passkeys can be used here (local sign-in).</summary>
    [Field("passkeys_available"), Caption("Passkeys available")]
    public bool PasskeysAvailable { get; set; }

    /// <summary>The key to type into the app by hand while setting it up (empty if nothing is pending).</summary>
    [MaxLength(128), Field("authenticator_key"), Caption("Key")]
    public string AuthenticatorKey { get; set; } = string.Empty;

    /// <summary>The <c>otpauth://</c> URL the app reads from the QR code while setting it up.</summary>
    [MaxLength(512), Field("authenticator_setup"), Caption("Scan with your authenticator app")]
    public string AuthenticatorSetup { get; set; } = string.Empty;

    /// <summary>The preview follows the choice before it is saved (it is saved on apply or on leaving).</summary>
    public static void Validations(ValidationBuilder<UserSettings> v)
    {
        v.OnChange(x => x.Language, x => x.Example = UserSettingsSource.Example(x.Language, x.Region));
        v.OnChange(x => x.Region, x => x.Example = UserSettingsSource.Example(x.Language, x.Region));
    }
}

/// <summary>A passkey of whoever opens "My passkeys": the name can be changed and the passkey removed.</summary>
[Table("my_passkey", Type = TableType.Virtual), Caption("My Passkey")]
public class MyPasskey : TableEntity
{
    /// <summary>The credential id (base64url), which the browser and the authenticator know it by.</summary>
    [Key, MaxLength(1400), Field("id"), Caption("Id")]
    public string Id { get; set; } = string.Empty;

    [MaxLength(100), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [Field("created_at"), Caption("Added")]
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Whether the authenticator keeps a copy elsewhere (a synced passkey of a password manager or phone).</summary>
    [Field("backed_up"), Caption("Synced")]
    public bool BackedUp { get; set; }
}
