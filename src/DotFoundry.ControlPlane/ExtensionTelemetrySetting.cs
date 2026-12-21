using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.ControlPlane;

/// <summary>
/// Whether platform staff allow sending an extension's telemetry to the endpoint its publisher declares
/// (<c>[assembly: Extension(Telemetry = …)]</c>). The permission is for that endpoint: a version that declares another one
/// sends nothing until staff allow the new one.
/// </summary>
[Table("extension_telemetry", DataPerCompany = false), Caption("Extension Telemetry")]
public class ExtensionTelemetrySetting : TableEntity
{
    [Key, MaxLength(128), Field("extension_id"), Caption("Extension")]
    public string ExtensionId { get; set; } = string.Empty;

    [Key, MaxLength(500), Field("endpoint"), Caption("Publisher Endpoint")]
    public string Endpoint { get; set; } = string.Empty;

    [Field("send_to_publisher"), Caption("Send to Publisher")]
    public bool SendToPublisher { get; set; }

    /// <summary>Key of the hashes that replace user and company names in what the publisher receives.</summary>
    [Field("hash_key"), Caption("Hash Key")]
    public Guid HashKey { get; set; } = Guid.NewGuid();
}
