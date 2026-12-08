using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Extensions;

/// <summary>Status of an uploaded package: validated by a Hangfire job and, if valid, installed at runtime.</summary>
public enum PackageStatus
{
    [Style(FieldStyle.Ambiguous)] Uploaded,
    [Style(FieldStyle.Ambiguous)] Validating,
    [Style(FieldStyle.StandardAccent)] Valid,
    [Style(FieldStyle.Unfavorable)] Invalid,
    [Style(FieldStyle.Favorable)] Installed,
    [Style(FieldStyle.Unfavorable)] Failed,
    [Style(FieldStyle.Subordinate)] Uninstalled,
    /// <summary>Only bundled libraries fail the API allow-list: it becomes valid once platform staff consents for this version.</summary>
    [Style(FieldStyle.Attention), Caption("Needs consent")] NeedsConsent,
}

/// <summary>
/// A <c>.nupkg</c> package uploaded from the extensions page: the whole file is stored in the tenant database together
/// with the validation report and its status. At startup, installed packages are loaded from here.
/// </summary>
[Table("extension_package", DataPerCompany = false), Caption("Extension Package"), NoChangeLog]
public class ExtensionPackage : TableEntity
{
    [MaxLength(100)]
    [Field("extension_id"), Caption("Extension")]
    public string ExtensionId { get; set; } = string.Empty;

    [MaxLength(200)]
    [Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(50)]
    [Field("version"), Caption("Version")]
    public string Version { get; set; } = string.Empty;

    [MaxLength(260)]
    [Field("file_name"), Caption("File")]
    public string FileName { get; set; } = string.Empty;

    [Field("content"), Caption("Content")]
    public byte[] Content { get; set; } = [];

    [Field("status"), Caption("Status")]
    public PackageStatus Status { get; set; }

    [Field("report"), Caption("Report")]
    public string? Report { get; set; }

    [Field("uploaded_at"), Caption("Uploaded")]
    public DateTimeOffset UploadedAt { get; set; }

    [Field("installed_at"), Caption("Installed")]
    public DateTimeOffset? InstalledAt { get; set; }

    /// <summary>The gallery it was downloaded from; empty if it was uploaded manually.</summary>
    [MaxLength(50)]
    [Field("source"), Caption("Source")]
    public string? Source { get; set; }

    /// <summary>Whether it installs itself as soon as validation accepts it (packages from a gallery).</summary>
    [Field("auto_install"), Caption("Install when valid")]
    public bool AutoInstall { get; set; }

    /// <summary>The newest compatible version found in the galleries on the last check; empty if up to date.</summary>
    [MaxLength(50)]
    [Field("available_version"), Caption("Update available")]
    public string? AvailableVersion { get; set; }

    /// <summary>The gallery that has that version.</summary>
    [MaxLength(50)]
    [Field("available_from"), Caption("Update from")]
    public string? AvailableFrom { get; set; }

    [Field("update_checked_at"), Caption("Updates checked")]
    public DateTimeOffset? UpdateCheckedAt { get; set; }

    /// <summary>
    /// The bundled libraries staff consented to for this package version, as JSON: assembly, SHA-256 and the findings that
    /// were accepted (<see cref="LibraryConsent"/>). A library whose bytes change is no longer covered.
    /// </summary>
    [Field("library_consent"), Caption("Consented libraries")]
    public string? LibraryConsent { get; set; }

    [MaxLength(250)]
    [Field("consented_by"), Caption("Consented by")]
    public string? ConsentedBy { get; set; }

    [Field("consented_at"), Caption("Consented")]
    public DateTimeOffset? ConsentedAt { get; set; }
}

/// <summary>One consented library of a package version, as stored in <see cref="ExtensionPackage.LibraryConsent"/>.</summary>
public sealed record LibraryConsent(string Assembly, string Sha256, IReadOnlyList<string> Findings)
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    public static string Write(IEnumerable<LibraryConsent> libraries) => System.Text.Json.JsonSerializer.Serialize(libraries, Json);

    public static IReadOnlyList<LibraryConsent> Read(string? json)
        => string.IsNullOrWhiteSpace(json) ? [] : System.Text.Json.JsonSerializer.Deserialize<List<LibraryConsent>>(json, Json) ?? [];

    /// <summary>Assembly name → SHA-256, as validation and loading take it.</summary>
    public static IReadOnlyDictionary<string, string>? Hashes(string? json)
    {
        var libraries = Read(json);
        return libraries.Count == 0 ? null : libraries.ToDictionary(l => l.Assembly, l => l.Sha256, StringComparer.OrdinalIgnoreCase);
    }
}
