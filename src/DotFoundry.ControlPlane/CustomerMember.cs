using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.ControlPlane;

/// <summary>El papel de una persona en una organización (26/11/2026).</summary>
public enum OrganizationRole
{
    /// <summary>Entra en los entornos de la organización con los roles que le asignen allí.</summary>
    Member,

    /// <summary>Administra la organización en el centro de administración: sus entornos, sus miembros y sus clientes de la API.</summary>
    Owner,
}

/// <summary>De dónde sale un miembro: del propio centro de administración o del proveedor de identidad externo (el Hub o el modo Oidc con organizaciones).</summary>
public enum MemberSource
{
    /// <summary>Lo da de alta un propietario o el personal de la plataforma en el centro de administración.</summary>
    Local,

    /// <summary>
    /// Lo copia la plataforma de las organizaciones que da el proveedor de identidad (el Hub o el claim del modo Oidc) al
    /// iniciar sesión o con sus avisos; el proveedor manda y aquí no se edita. Antes se llamaba <c>Hub</c> (mismo valor).
    /// </summary>
    External,
}

/// <summary>
/// Un miembro de una organización (un cliente de la plataforma, 26/11/2026): el usuario de la plataforma, por su id en la
/// seguridad, y su papel. Quien no es miembro no entra en los entornos de la organización, salvo el personal de la
/// plataforma (superadministradores y técnicos). Con organizaciones externas (Hub, Oidc con claim) las filas son la copia local de lo que da el proveedor.
/// </summary>
[Table("customer_member", DataPerCompany = false), Caption("Organization Member")]
public class CustomerMember : TableEntity
{
    [Key, MaxLength(40), Field("customer_code"), Caption("Organization")]
    public string CustomerCode { get; set; } = string.Empty;

    /// <summary>El id del usuario en <c>dotfoundry_security.user</c>.</summary>
    [Key, Field("user_id"), Caption("User")]
    public Guid UserId { get; set; }

    [Field("role"), Caption("Role")]
    public OrganizationRole Role { get; set; }

    [Field("source"), Caption("Source")]
    public MemberSource Source { get; set; }
}
