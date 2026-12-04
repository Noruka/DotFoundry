using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Runtime.RoleCenters;
using DotFoundry.Security.Model;
using DotFoundry.Tables;

// Las pantallas de seguridad son páginas de una extensión de sistema (15/10/2026): sus tablas son virtuales sobre ASP.NET
// Core Identity y OpenIddict, que viven en el plano de control para toda la plataforma. Se cargan en todos los entornos.
[assembly: DotFoundry.Extensions.Extension(DotFoundry.Security.Platform.SecurityExtension.Id, Name = "DotFoundry Security", Schema = DotFoundry.Security.SecurityDefaults.Schema)]

namespace DotFoundry.Security.Platform;

public static class SecurityExtension
{
    public const string Id = "dotfoundry.security";
}

/// <summary>
/// Un usuario visto desde un entorno (26/11/2026: los miembros de la organización del entorno, con sus roles allí). Sin
/// <c>[Key]</c>: su SystemId es el id del usuario.
/// </summary>
[Table("user", Type = TableType.Virtual), Caption("User")]
public class PlatformUser : TableEntity
{
    [MaxLength(256), Field("email"), Caption("E-mail")]
    public string Email { get; set; } = string.Empty;

    [MaxLength(100), Field("display_name"), Caption("Full name")]
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>El código con el que el usuario sale en los registros (<c>%me</c> en los filtros); vacío, se propone uno a partir del correo.</summary>
    [MaxLength(50), Field("user_code"), Caption("User code")]
    public string? UserCode { get; set; }

    /// <summary>Solo se escribe: al guardarla se pone como contraseña del usuario; nunca se lee.</summary>
    [MaxLength(128), Field("password"), Caption("Password")]
    public string? Password { get; set; }

    /// <summary>Con inicio de sesión externo (Hub u Oidc) no hay contraseñas: la ficha no enseña el campo.</summary>
    [Field("signs_in_externally"), Caption("Signs in with the provider")]
    public bool SignsInExternally { get; set; }

    /// <summary>Un usuario bloqueado no puede iniciar sesión y su sesión deja de valer.</summary>
    [Field("locked"), Caption("Locked")]
    public bool Locked { get; set; }

    /// <summary>El perfil (Role Center) con el que entra en este entorno; vacío, el perfil por defecto.</summary>
    [MaxLength(30), Field("profile_code"), Caption("Profile")]
    [TableRelation(typeof(Profile), DisplayField = nameof(Profile.Caption))]
    public string? ProfileCode { get; set; }

    [MaxLength(10), Field("language"), Caption("Language")]
    [TableRelation(typeof(PlatformLanguage), DisplayField = nameof(PlatformLanguage.Name))]
    public string? Language { get; set; }

    [MaxLength(10), Field("region"), Caption("Region")]
    [TableRelation(typeof(PlatformRegion), DisplayField = nameof(PlatformRegion.Name))]
    public string? Region { get; set; }

    /// <summary>Los roles que tiene en este entorno (los de la plataforma, los de la organización y los del entorno); se cambian en la subpágina de roles de la ficha.</summary>
    [Field("roles"), Caption("Roles")]
    public string Roles { get; set; } = string.Empty;

    /// <summary>Su papel en la organización del entorno.</summary>
    [Field("organization_role"), Caption("Organization role")]
    public DotFoundry.ControlPlane.OrganizationRole OrganizationRole { get; set; }
}

/// <summary>Dónde vale un rol asignado desde un entorno (26/11/2026).</summary>
public enum RoleScope
{
    /// <summary>Solo en este entorno.</summary>
    Environment,

    /// <summary>En todos los entornos de la organización.</summary>
    Organization,
}

/// <summary>Un rol de un usuario en el entorno o en toda su organización (26/11/2026).</summary>
[Table("user_role", Type = TableType.Virtual), Caption("User Role")]
public class PlatformUserRole : TableEntity
{
    [Key, Field("user_id"), Caption("User")]
    [TableRelation(typeof(PlatformUser), nameof(SystemId), DisplayField = nameof(PlatformUser.Email))]
    public Guid UserId { get; set; }

    [Key, MaxLength(256), Field("role_name"), Caption("Role")]
    [TableRelation(typeof(PlatformRole), DisplayField = nameof(PlatformRole.Description))]
    public string RoleName { get; set; } = string.Empty;

    [Key, Field("scope"), Caption("Applies to")]
    public RoleScope Scope { get; set; }
}

/// <summary>Un rol: junta conjuntos de permisos y se asigna a usuarios y a clientes de la API.</summary>
[Table("role", Type = TableType.Virtual), Caption("Role")]
public class PlatformRole : TableEntity
{
    [Key, MaxLength(256), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(250), Field("description"), Caption("Description")]
    public string? Description { get; set; }

    /// <summary>Administrator y Anonymous: no se borran ni se renombran.</summary>
    [Field("is_system"), Caption("System")]
    public bool IsSystem { get; set; }

    /// <summary>La organización dueña del rol (26/11/2026); vacía, un rol compartido por toda la plataforma que solo cambia su personal.</summary>
    [MaxLength(40), Field("customer_code"), Caption("Organization")]
    public string? CustomerCode { get; set; }

    [Field("users"), Caption("Users")]
    public int Users { get; set; }

    [Field("clients"), Caption("API clients")]
    public int Clients { get; set; }

    [Field("permission_sets"), Caption("Permission sets")]
    public string PermissionSets { get; set; } = string.Empty;
}

/// <summary>Un conjunto de permisos de un rol.</summary>
[Table("role_permission_set", Type = TableType.Virtual), Caption("Role Permission Set")]
public class PlatformRolePermissionSet : TableEntity
{
    [Key, MaxLength(256), Field("role_name"), Caption("Role")]
    [TableRelation(typeof(PlatformRole))]
    public string RoleName { get; set; } = string.Empty;

    [Key, MaxLength(20), Field("permission_set_code"), Caption("Permission set")]
    [TableRelation(typeof(PlatformPermissionSet), DisplayField = nameof(PlatformPermissionSet.Name))]
    public string PermissionSetCode { get; set; } = string.Empty;
}

/// <summary>Un conjunto de permisos.</summary>
[Table("permission_set", Type = TableType.Virtual), Caption("Permission Set")]
public class PlatformPermissionSet : TableEntity
{
    [Key, MaxLength(20), Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>SUPER, LOGIN y los que declaran las extensiones en código: de solo lectura.</summary>
    [Field("is_system"), Caption("System")]
    public bool IsSystem { get; set; }

    /// <summary>La organización dueña del conjunto (26/11/2026); vacía, compartido por toda la plataforma.</summary>
    [MaxLength(40), Field("customer_code"), Caption("Organization")]
    public string? CustomerCode { get; set; }

    [Field("entries"), Caption("Lines")]
    public int Entries { get; set; }
}

/// <summary>Una línea de un conjunto: un objeto (o <c>*</c>, todos los de su tipo) y sus permisos.</summary>
[Table("permission_entry", Type = TableType.Virtual), Caption("Permission")]
public class PlatformPermissionEntry : TableEntity
{
    [Key, MaxLength(20), Field("set_code"), Caption("Permission set")]
    [TableRelation(typeof(PlatformPermissionSet))]
    public string SetCode { get; set; } = string.Empty;

    [Key, Field("object_type"), Caption("Object type")]
    public PermissionObjectType ObjectType { get; set; }

    /// <summary>La tabla (<c>esquema.tabla</c>) o la página (nombre completo del tipo), o <c>*</c> para todas las de su tipo.</summary>
    [Key, MaxLength(300), Field("object_name"), Caption("Object")]
    [TableRelation(typeof(PlatformObject), DisplayField = nameof(PlatformObject.Caption))]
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

    /// <summary>Permisos indirectos sobre la tabla: solo para el código que los declara (03/12/2026).</summary>
    [Field("indirect"), Caption("Indirect")]
    public TablePermission Indirect { get; set; }

    /// <summary>Si el conjunto es de sistema (sus líneas no se cambian).</summary>
    [Field("system_set"), Caption("System")]
    public bool SystemSet { get; set; }
}

/// <summary>Las tablas y páginas instaladas en el entorno, para elegir el objeto de un permiso.</summary>
[Table("object", Type = TableType.Virtual), Caption("Object")]
public class PlatformObject : TableEntity
{
    [Key, MaxLength(300), Field("object_name"), Caption("Object")]
    public string ObjectName { get; set; } = string.Empty;

    [Field("object_type"), Caption("Object type")]
    public PermissionObjectType ObjectType { get; set; }

    [MaxLength(250), Field("caption"), Caption("Caption")]
    public string Caption { get; set; } = string.Empty;

    [MaxLength(200), Field("extension_name"), Caption("Extension")]
    public string ExtensionName { get; set; } = string.Empty;
}

/// <summary>Un cliente de la API (máquina a máquina, <c>client_credentials</c>). Sin <c>[Key]</c>: su SystemId es el de la aplicación de OpenIddict.</summary>
[Table("api_client", Type = TableType.Virtual), Caption("API Client")]
public class PlatformApiClient : TableEntity
{
    [MaxLength(100), Field("display_name"), Caption("Name")]
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Lo genera la plataforma al crear el cliente.</summary>
    [MaxLength(100), Field("client_id"), Caption("Client ID")]
    public string ClientId { get; set; } = string.Empty;

    /// <summary>Solo tiene valor justo después de crear el cliente o de pedir un secreto nuevo: OpenIddict guarda el hash.</summary>
    [MaxLength(100), Field("secret"), Caption("Client secret")]
    public string? Secret { get; set; }

    /// <summary>La organización del cliente (26/11/2026): solo entra en sus entornos. Vacía, un cliente de la plataforma (solo su personal).</summary>
    [MaxLength(40), Field("customer_code"), Caption("Organization")]
    [TableRelation(typeof(DotFoundry.Runtime.Platform.PlatformCustomer), DisplayField = nameof(DotFoundry.Runtime.Platform.PlatformCustomer.Name))]
    public string? CustomerCode { get; set; }

    /// <summary>Los entornos a los que se limita (<c>cliente/entorno</c>, separados por comas); vacío, todos (los de su organización, si tiene).</summary>
    [Field("environments"), Caption("Environments")]
    public string Environments { get; set; } = string.Empty;

    [Field("roles"), Caption("Roles")]
    public string Roles { get; set; } = string.Empty;
}

/// <summary>Un rol de un cliente de la API.</summary>
[Table("api_client_role", Type = TableType.Virtual), Caption("API Client Role")]
public class PlatformApiClientRole : TableEntity
{
    [Key, Field("client_id"), Caption("API client")]
    [TableRelation(typeof(PlatformApiClient), nameof(SystemId), DisplayField = nameof(PlatformApiClient.DisplayName))]
    public Guid ClientId { get; set; }

    [Key, MaxLength(256), Field("role_name"), Caption("Role")]
    [TableRelation(typeof(PlatformRole), DisplayField = nameof(PlatformRole.Description))]
    public string RoleName { get; set; } = string.Empty;
}

/// <summary>
/// Un miembro de una organización en el centro de administración (26/11/2026), por su correo: al añadir uno que no existe
/// se crea el usuario. En modo Hub las filas son la copia del Hub y no se cambian aquí.
/// </summary>
[Table("organization_member", Type = TableType.Virtual), Caption("Organization Member")]
public class OrganizationMember : TableEntity
{
    [Key, MaxLength(40), Field("customer_code"), Caption("Organization")]
    [TableRelation(typeof(DotFoundry.Runtime.Platform.PlatformCustomer), DisplayField = nameof(DotFoundry.Runtime.Platform.PlatformCustomer.Name))]
    public string CustomerCode { get; set; } = string.Empty;

    [Key, MaxLength(256), Field("email"), Caption("E-mail")]
    public string Email { get; set; } = string.Empty;

    [MaxLength(100), Field("display_name"), Caption("Full name")]
    public string DisplayName { get; set; } = string.Empty;

    [Field("role"), Caption("Role")]
    public DotFoundry.ControlPlane.OrganizationRole Role { get; set; }

    [Field("source"), Caption("Source")]
    public DotFoundry.ControlPlane.MemberSource Source { get; set; }

    /// <summary>Solo para un usuario nuevo: su contraseña. Se escribe y no se lee.</summary>
    [MaxLength(128), Field("password"), Caption("Password")]
    public string? Password { get; set; }

    /// <summary>Con inicio de sesión externo (Hub u Oidc) no hay contraseñas: la ficha no enseña el campo.</summary>
    [Field("signs_in_externally"), Caption("Signs in with the provider")]
    public bool SignsInExternally { get; set; }

    [Field("user_id"), Caption("User ID")]
    public Guid UserId { get; set; }
}

/// <summary>
/// Un usuario de la plataforma en el centro de administración (26/11/2026), con sus roles de la plataforma y sus
/// organizaciones. Solo para el personal de la plataforma. Sin <c>[Key]</c>: su SystemId es el id del usuario.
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

    /// <summary>Con inicio de sesión externo (Hub u Oidc) no hay contraseñas: la ficha no enseña el campo.</summary>
    [Field("signs_in_externally"), Caption("Signs in with the provider")]
    public bool SignsInExternally { get; set; }

    [Field("locked"), Caption("Locked")]
    public bool Locked { get; set; }

    /// <summary>Los roles que valen en toda la plataforma (Administrator, Technician…).</summary>
    [Field("platform_roles"), Caption("Platform roles")]
    public string PlatformRoles { get; set; } = string.Empty;

    [Field("organizations"), Caption("Organizations")]
    public string Organizations { get; set; } = string.Empty;

    /// <summary>Enlazado con una identidad del proveedor externo (el Hub o el modo Oidc): es su usuario sombra.</summary>
    [Field("external"), Caption("External sign-in")]
    public bool External { get; set; }
}

/// <summary>Un rol de la plataforma de un usuario (vale en todas partes).</summary>
[Table("platform_user_role", Type = TableType.Virtual), Caption("Platform Role")]
public class CenterUserRole : TableEntity
{
    [Key, Field("user_id"), Caption("User")]
    [TableRelation(typeof(CenterUser), nameof(SystemId), DisplayField = nameof(CenterUser.Email))]
    public Guid UserId { get; set; }

    [Key, MaxLength(256), Field("role_name"), Caption("Role")]
    [TableRelation(typeof(PlatformRole), DisplayField = nameof(PlatformRole.Description))]
    public string RoleName { get; set; } = string.Empty;
}

/// <summary>Un idioma de la interfaz.</summary>
[Table("language", Type = TableType.Virtual), Caption("Language")]
public class PlatformLanguage : TableEntity
{
    [Key, MaxLength(10), Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;
}

/// <summary>Una región: el formato de fechas, números y moneda.</summary>
[Table("region", Type = TableType.Virtual), Caption("Region")]
public class PlatformRegion : TableEntity
{
    [Key, MaxLength(10), Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;
}

/// <summary>El código que pide «Turn on two-step verification»: el primero que muestra la app recién configurada.</summary>
[Table("two_step_code", Type = TableType.Virtual), Caption("Turn on two-step verification")]
public class TwoStepCode : TableEntity
{
    [MaxLength(6), Field("code"), Caption("Code from the app")]
    public string Code { get; set; } = string.Empty;
}

/// <summary>
/// «My settings» de quien la abre (punto 17): su idioma y su región. Una sola fila, la del usuario actual; la abre
/// cualquier usuario con sesión (conjunto LOGIN).
/// </summary>
[Table("user_settings", Type = TableType.Virtual), Caption("My Settings")]
public class UserSettings : SetupTable
{
    [MaxLength(256), Field("user_name"), Caption("User")]
    public string UserName { get; set; } = string.Empty;

    /// <summary>Vacío: el idioma del navegador.</summary>
    [MaxLength(10), Field("language"), Caption("Language")]
    [TableRelation(typeof(PlatformLanguage), DisplayField = nameof(PlatformLanguage.Name))]
    public string? Language { get; set; }

    /// <summary>Vacío: la del idioma.</summary>
    [MaxLength(10), Field("region"), Caption("Region")]
    [TableRelation(typeof(PlatformRegion), DisplayField = nameof(PlatformRegion.Name))]
    public string? Region { get; set; }

    /// <summary>Vacía: la del navegador. Corta los días y los meses de los gráficos e indicadores por periodo.</summary>
    [MaxLength(64), Field("time_zone"), Caption("Time zone")]
    [TableRelation(typeof(DotFoundry.Runtime.Platform.PlatformTimeZone), DisplayField = nameof(DotFoundry.Runtime.Platform.PlatformTimeZone.Name))]
    public string? TimeZone { get; set; }

    /// <summary>Una fecha y un importe con la región elegida, para ver el formato.</summary>
    [Field("example"), Caption("Example")]
    public string Example { get; set; } = string.Empty;

    /// <summary>Si al iniciar sesión se pide el código de la app de autenticación (03/12/2026, auditoría S-04).</summary>
    [Field("two_step_verification"), Caption("Two-step verification")]
    public bool TwoStepVerification { get; set; }

    /// <summary>La clave para escribirla a mano en la app, mientras se configura (vacía si no hay nada pendiente).</summary>
    [MaxLength(128), Field("authenticator_key"), Caption("Key")]
    public string AuthenticatorKey { get; set; } = string.Empty;

    /// <summary>La dirección <c>otpauth://</c> que la app lee del código QR, mientras se configura.</summary>
    [MaxLength(512), Field("authenticator_setup"), Caption("Scan with your authenticator app")]
    public string AuthenticatorSetup { get; set; } = string.Empty;

    /// <summary>El ejemplo sigue a lo elegido antes de guardarlo (se guarda al aplicar o al salir).</summary>
    public override void OnValidate(string fieldName)
    {
        if (fieldName is nameof(Language) or nameof(Region))
            Example = UserSettingsSource.Example(Language, Region);
    }
}
