using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.ControlPlane;

/// <summary>Tipo de entorno: el de producción y los sandbox para pruebas y desarrollo.</summary>
public enum EnvironmentType
{
    Production,
    Sandbox,
}

/// <summary>Estado del entorno: los cambios de estado los hacen los jobs de aprovisionamiento.</summary>
public enum EnvironmentState
{
    /// <summary>Creación encolada o en curso: la base de datos aún no está lista.</summary>
    [Style(FieldStyle.Ambiguous)] Creating,
    /// <summary>Copia desde otro entorno en curso.</summary>
    [Style(FieldStyle.Ambiguous)] Copying,
    /// <summary>Listo para usarse.</summary>
    [Style(FieldStyle.Favorable)] Active,
    /// <summary>Borrado encolado o en curso.</summary>
    [Style(FieldStyle.Ambiguous)] Deleting,
    /// <summary>La última operación falló; el detalle está en <see cref="TenantEnvironment.StatusMessage"/>.</summary>
    [Style(FieldStyle.Unfavorable)] Failed,
}

/// <summary>
/// Un entorno de un cliente: su propia base de datos de PostgreSQL en el mismo servidor, con sus extensiones instaladas y
/// sus empresas. El nombre es único en toda la plataforma y es lo que la sesión usa para elegirlo.
/// </summary>
[Table("environment", DataPerCompany = false), Caption("Environment")]
public class TenantEnvironment : TableEntity
{
    /// <summary>Nombre único en la plataforma, en minúsculas (<c>production</c>, <c>acme-sandbox</c>).</summary>
    [Key, MaxLength(40), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(40), Field("customer_code"), Caption("Customer")]
    public string CustomerCode { get; set; } = string.Empty;

    [Field("type"), Caption("Type")]
    public EnvironmentType Type { get; set; }

    [Field("state"), Caption("State")]
    public EnvironmentState State { get; set; } = EnvironmentState.Creating;

    /// <summary>Nombre de la base de datos en el servidor de PostgreSQL de la plataforma.</summary>
    [MaxLength(63), Field("database_name"), Caption("Database")]
    public string DatabaseName { get; set; } = string.Empty;

    /// <summary>Entorno del que se copió, si es una copia.</summary>
    [MaxLength(40), Field("copied_from"), Caption("Copied from")]
    public string? CopiedFrom { get; set; }

    /// <summary>
    /// Zona horaria del entorno (identificador IANA, como <c>Europe/Madrid</c>) para lo que corre sin navegador: jobs, API y
    /// correos. Null, la de la plataforma (<c>DotFoundry:TimeZone</c>).
    /// </summary>
    [MaxLength(64), Field("time_zone"), Caption("Time zone")]
    public string? TimeZone { get; set; }

    /// <summary>Resultado de la última operación (creación, copia, borrado): «OK» o el error.</summary>
    [Field("status_message"), Caption("Status")]
    public string? StatusMessage { get; set; }

    /// <summary>Cuándo quedó lista por última vez.</summary>
    [Field("ready_at"), Caption("Ready")]
    public DateTimeOffset? ReadyAt { get; set; }

    /// <summary>
    /// Sin licencia base de la plataforma (24/11/2026, Shiruka): el entorno se mantiene hasta esta fecha (30 días de gracia)
    /// y después se borra. Null: con licencia o sin licenciamiento.
    /// </summary>
    [Field("license_grace_until"), Caption("Grace period until")]
    public DateTimeOffset? LicenseGraceUntil { get; set; }

    public override void OnInsert()
    {
        TestField(Name, nameof(Name));
        TestField(CustomerCode, nameof(CustomerCode));
        TestField(DatabaseName, nameof(DatabaseName));
    }
}
