using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>What a <see cref="PermissionInformation"/> row grants access to.</summary>
public enum PermissionObjectKind
{
    Table,
    Page,
    Report,
}

/// <summary>
/// A permission set declared in code (<c>[PermissionSet]</c>). Sets created by administrators in the
/// <i>Permission Sets</i> page are data, not metadata, and are not listed.
/// </summary>
[Table("permission_set_information", Type = TableType.Virtual), Caption("Permission Set Information")]
public class PermissionSetInformation : TableEntity
{
    [Key, MaxLength(50), Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(250), Field("set_name"), Caption("Name")]
    public string SetName { get; set; } = string.Empty;

    [MaxLength(200), Field("extension_name"), Caption("Extension")]
    public string ExtensionName { get; set; } = string.Empty;

    [Field("table_count"), Caption("Tables")]
    public int TableCount { get; set; }

    [Field("page_count"), Caption("Pages")]
    public int PageCount { get; set; }

    [Field("report_count"), Caption("Reports")]
    public int ReportCount { get; set; }

    /// <summary>Tables its code can use on behalf of the user without the user having the permission.</summary>
    [Field("indirect_count"), Caption("Indirect")]
    public int IndirectCount { get; set; }
}

/// <summary>A permission of a <see cref="PermissionSetInformation"/> set: a table with its rights, a page or a report.</summary>
[Table("permission_information", Type = TableType.Virtual), Caption("Permission Information")]
public class PermissionInformation : TableEntity
{
    [Key, MaxLength(50), Field("set_code"), Caption("Permission set")]
    public string SetCode { get; set; } = string.Empty;

    [Key, Field("object_kind"), Caption("Object type")]
    public PermissionObjectKind ObjectKind { get; set; }

    /// <summary><c>schema.table</c> for a table, the class's full name for a page or a report.</summary>
    [Key, MaxLength(300), Field("object_name"), Caption("Object")]
    public string ObjectName { get; set; } = string.Empty;

    /// <summary>The caption of the table, page or report.</summary>
    [MaxLength(250), Field("object_caption"), Caption("Object caption")]
    public string ObjectCaption { get; set; } = string.Empty;

    /// <summary>An indirect table permission: only through code that runs on the user's behalf.</summary>
    [Key, Field("indirect"), Caption("Indirect")]
    public bool Indirect { get; set; }

    [Field("read"), Caption("Read")]
    public bool Read { get; set; }

    [Field("insert"), Caption("Insert")]
    public bool Insert { get; set; }

    [Field("modify"), Caption("Modify")]
    public bool Modify { get; set; }

    [Field("delete"), Caption("Delete")]
    public bool Delete { get; set; }
}
