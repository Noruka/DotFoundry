using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Extensibility;

/// <summary>
/// Which version of each extension has gone through the install steps in this environment (extensions compiled with the
/// host and installed packages alike). When a model is applied it is compared with the assembly version: no row means
/// install; a lower version means upgrade. Environment-wide table.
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

    /// <summary>Companies where the per-company install already ran, separated by "|", so a retry does not repeat it.</summary>
    [Field("installed_companies"), Caption("Installed Companies")]
    public string InstalledCompanies { get; set; } = string.Empty;
}

/// <summary>An executed upgrade tag (<c>UpgradeContext.SetTagAsync</c>), per extension and, for per-company steps, per company.</summary>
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
