using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.ControlPlane;

/// <summary>Un cliente de la plataforma: tiene uno o varios entornos.</summary>
[Table("customer", DataPerCompany = false), Caption("Customer")]
public class Customer : TableEntity
{
    /// <summary>Código estable, en minúsculas (<c>acme</c> o un GUID como <c>77f3b87b-3ce3-472c-b539-8f7f349b4feb</c>): es el tenant de la dirección y forma parte del nombre de las bases de datos de sus entornos.</summary>
    [Key, MaxLength(40), Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(200), Field("contact_email"), Caption("Contact e-mail")]
    public string? ContactEmail { get; set; }

    /// <summary>
    /// La organización de este cliente en el proveedor de identidad y licencias externo (la del Dynasoft Hub, por ejemplo),
    /// si la instalación usa uno (24/11/2026). Sin proveedor externo, vacío. Un cliente nuevo de una organización usa su
    /// GUID como <see cref="Code"/>.
    /// </summary>
    [Field("external_organization_id"), Caption("External organization")]
    public Guid? ExternalOrganizationId { get; set; }

    /// <summary>Bloqueado: la organización se dio de baja en el proveedor externo. Nadie entra en sus entornos; no se borra nada.</summary>
    [Field("blocked"), Caption("Blocked")]
    public bool Blocked { get; set; }

    public override void OnInsert()
    {
        TestField(Code, nameof(Code));
        TestField(Name, nameof(Name));
    }
}
