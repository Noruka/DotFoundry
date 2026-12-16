using System.ComponentModel.DataAnnotations;
using DotFoundry.Files;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Storage;

/// <summary>
/// A file in the environment's storage: a record attachment (<see cref="RecordId"/>) or the file of a
/// <see cref="MediaAttribute"/> field (<see cref="FieldName"/>). The bytes live in storage (<see cref="IBlobStore"/>)
/// under the environment prefix, with the key <c>env/{database}/files/{id}</c>; the row is the source of truth and the
/// cleanup deletes objects without a row. Per company, in the platform schema.
/// </summary>
[Table("stored_file"), Caption("Stored File"), NoChangeLog]
public class StoredFile : TableEntity
{
    [Key]
    [Field("id"), Caption("ID")]
    public Guid Id { get; set; }

    [MaxLength(250)]
    [Field("file_name"), Caption("File Name")]
    public string FileName { get; set; } = string.Empty;

    [MaxLength(150)]
    [Field("content_type"), Caption("Content Type")]
    public string ContentType { get; set; } = "application/octet-stream";

    [Field("size"), Caption("Size")]
    public long Size { get; set; }

    /// <summary>SHA-256 hash of the content, in hexadecimal.</summary>
    [MaxLength(64)]
    [Field("sha256"), Caption("SHA-256")]
    public string Sha256 { get; set; } = string.Empty;

    /// <summary>The table of the record or field, as <c>schema.table</c>: downloading requires read access to it.</summary>
    [MaxLength(130)]
    [Field("table_name"), Caption("Table")]
    public string? TableName { get; set; }

    /// <summary>For an attachment, the record's <c>SystemId</c>; deleting the record deletes the attachment.</summary>
    [Field("record_id"), Caption("Record ID")]
    public Guid? RecordId { get; set; }

    /// <summary>For a <c>[Media]</c> field file, the field key (<c>Property</c> or <c>Extension.Property</c>).</summary>
    [MaxLength(130)]
    [Field("field_name"), Caption("Field")]
    public string? FieldName { get; set; }

    /// <summary>
    /// The store holding the bytes: <c>database</c>, <c>local</c>, <c>s3</c> or an extension handler's full type name. Empty
    /// for files saved before stores were recorded (<see cref="EffectiveFileStorage.LegacyStore"/>).
    /// </summary>
    [MaxLength(250)]
    [Field("storage"), Caption("Store")]
    public string Storage { get; set; } = string.Empty;

    public StoredFileInfo ToInfo() => new(Id, FileName, ContentType, Size, Sha256, SystemCreatedAt, SystemCreatedBy);
}
