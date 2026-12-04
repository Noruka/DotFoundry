using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Extensibility;

/// <summary>
/// Qué versión de cada extensión ha pasado por los pasos de instalación en este entorno (las compiladas con el host y
/// los paquetes instalados por igual). Al aplicar un modelo se compara con la versión del ensamblado: sin fila, se instala;
/// con una versión menor, se actualiza. Tabla compartida del entorno.
/// </summary>
[Table("installed_extension", DataPerCompany = false), Caption("Installed Extension"), NoChangeLog]
public class InstalledExtension : TableEntity
{
    [Key, MaxLength(100)]
    [Field("extension_id"), Caption("Extension")]
    public string ExtensionId { get; set; } = string.Empty;

    [MaxLength(50)]
    [Field("version"), Caption("Version")]
    public string Version { get; set; } = string.Empty;

    [Field("installed_at"), Caption("Installed")]
    public DateTimeOffset InstalledAt { get; set; }

    [Field("upgraded_at"), Caption("Upgraded")]
    public DateTimeOffset? UpgradedAt { get; set; }

    /// <summary>Empresas en las que ya corrió la instalación por empresa, separadas por «|», para no repetirla al reintentar.</summary>
    [Field("installed_companies"), Caption("Installed Companies")]
    public string InstalledCompanies { get; set; } = string.Empty;
}

/// <summary>Una etiqueta de upgrade ejecutada (<c>UpgradeContext.SetTagAsync</c>), por extensión y, si el paso fue por empresa, por empresa.</summary>
[Table("upgrade_tag", DataPerCompany = false), Caption("Upgrade Tag"), NoChangeLog]
public class UpgradeTag : TableEntity
{
    [MaxLength(100)]
    [Field("extension_id"), Caption("Extension")]
    public string ExtensionId { get; set; } = string.Empty;

    [MaxLength(200)]
    [Field("tag"), Caption("Tag")]
    public string Tag { get; set; } = string.Empty;

    [MaxLength(30)]
    [Field("company"), Caption("Company")]
    public string? Company { get; set; }

    [Field("set_at"), Caption("Set")]
    public DateTimeOffset SetAt { get; set; }
}
