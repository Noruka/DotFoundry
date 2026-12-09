using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.ControlPlane;

/// <summary>Declared removed so the schema synchronizer drops the table where it still exists.</summary>
[Table("environment_license", DataPerCompany = false), Caption("Environment License"), Obsoleted(ObsoleteState.Removed, "Extension licensing was removed.")]
public class EnvironmentLicense : TableEntity
{
    [Key, MaxLength(40), Field("environment_name"), Caption("Environment")]
    public string EnvironmentName { get; set; } = string.Empty;
}
