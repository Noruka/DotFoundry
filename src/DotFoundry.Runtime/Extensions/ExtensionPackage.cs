using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Extensions;

/// <summary>Estado de un paquete subido: validado por un job de Hangfire y, si es válido, instalado en caliente.</summary>
public enum PackageStatus
{
    [Style(FieldStyle.Ambiguous)] Uploaded,
    [Style(FieldStyle.Ambiguous)] Validating,
    [Style(FieldStyle.StandardAccent)] Valid,
    [Style(FieldStyle.Unfavorable)] Invalid,
    [Style(FieldStyle.Favorable)] Installed,
    [Style(FieldStyle.Unfavorable)] Failed,
    [Style(FieldStyle.Subordinate)] Uninstalled,
}

/// <summary>
/// Un paquete <c>.nupkg</c> subido desde la pantalla de extensiones (estilo PTE): el archivo entero se guarda en la base de
/// datos del tenant, con el informe de la validación y su estado. Al arrancar, los que están instalados se cargan de aquí.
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

    /// <summary>La galería de la que se descargó (03/12/2026); vacío, se subió a mano.</summary>
    [MaxLength(50)]
    [Field("source"), Caption("Source")]
    public string? Source { get; set; }

    /// <summary>Si se instala sola en cuanto la validación la da por válida (lo que viene de una galería).</summary>
    [Field("auto_install"), Caption("Install when valid")]
    public bool AutoInstall { get; set; }

    /// <summary>La versión compatible más nueva encontrada en las galerías en la última comprobación; vacío, está al día.</summary>
    [MaxLength(50)]
    [Field("available_version"), Caption("Update available")]
    public string? AvailableVersion { get; set; }

    /// <summary>La galería que tiene esa versión.</summary>
    [MaxLength(50)]
    [Field("available_from"), Caption("Update from")]
    public string? AvailableFrom { get; set; }

    [Field("update_checked_at"), Caption("Updates checked")]
    public DateTimeOffset? UpdateCheckedAt { get; set; }
}
