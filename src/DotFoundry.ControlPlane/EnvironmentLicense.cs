using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.ControlPlane;

/// <summary>
/// La última comprobación de licencias de un entorno (24/11/2026): qué productos puede usar y hasta cuándo, un resumen
/// firmado de lo que dijo el licenciador. La escribe el licenciador activo (el del Dynasoft Hub, por
/// ejemplo) y la lee la plataforma para decidir sin preguntarle. Sin licenciamiento, la tabla queda vacía.
/// </summary>
[Table("environment_license", DataPerCompany = false), Caption("Environment License")]
public class EnvironmentLicense : TableEntity
{
    [Key, MaxLength(40), Field("environment_name"), Caption("Environment")]
    public string EnvironmentName { get; set; } = string.Empty;

    /// <summary>Cuándo respondió el licenciador por última vez.</summary>
    [Field("checked_at"), Caption("Checked at")]
    public DateTimeOffset? CheckedAt { get; set; }

    /// <summary>Cuándo se intentó por última vez (con respuesta o sin ella).</summary>
    [Field("attempted_at"), Caption("Attempted at")]
    public DateTimeOffset? AttemptedAt { get; set; }

    /// <summary>La organización que el licenciador reconoce para el entorno; vacía si aún no la reconoce.</summary>
    [Field("organization_id"), Caption("Organization")]
    public Guid? OrganizationId { get; set; }

    /// <summary>
    /// Los productos con su estado, periodo, días sin comunicar, módulos, funcionalidades y límites, en JSON
    /// (<c>LicensedProduct</c> del runtime).
    /// </summary>
    [Field("products"), Caption("Products")]
    public string Products { get; set; } = "[]";

    /// <summary>El justificante firmado del licenciador, para comprobarlo de nuevo sin conexión.</summary>
    [Field("token"), Caption("Token")]
    public string? Token { get; set; }

    /// <summary>El error de la última comprobación fallida; vacío si fue bien.</summary>
    [Field("last_error"), Caption("Last error")]
    public string? LastError { get; set; }
}
