using System.ComponentModel.DataAnnotations;
using DotFoundry.Files;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Storage;

/// <summary>
/// Un archivo del almacenamiento del entorno (15/10/2026): un adjunto de un registro (<see cref="RecordId"/>)
/// o el archivo de un campo <see cref="MediaAttribute"/> (<see cref="FieldName"/>). Los bytes
/// están en el almacenamiento (<see cref="IBlobStore"/>) bajo el prefijo del entorno, con la clave
/// <c>env/{base de datos}/files/{id}</c>; la fila es la fuente de verdad y un objeto sin fila lo borra la limpieza. Por
/// empresa, en el esquema de la plataforma.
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

    /// <summary>Huella SHA-256 del contenido, en hexadecimal.</summary>
    [MaxLength(64)]
    [Field("sha256"), Caption("SHA-256")]
    public string Sha256 { get; set; } = string.Empty;

    /// <summary>La tabla del registro o del campo, como <c>esquema.tabla</c>: descargar exige poder leerla.</summary>
    [MaxLength(130)]
    [Field("table_name"), Caption("Table")]
    public string? TableName { get; set; }

    /// <summary>En un adjunto, la <c>SystemId</c> del registro; borrar el registro borra el adjunto.</summary>
    [Field("record_id"), Caption("Record ID")]
    public Guid? RecordId { get; set; }

    /// <summary>En el archivo de un campo <c>[Media]</c>, la clave del campo (<c>Propiedad</c> o <c>Extensión.Propiedad</c>).</summary>
    [MaxLength(130)]
    [Field("field_name"), Caption("Field")]
    public string? FieldName { get; set; }

    public StoredFileInfo ToInfo() => new(Id, FileName, ContentType, Size, Sha256, SystemCreatedAt, SystemCreatedBy);
}
