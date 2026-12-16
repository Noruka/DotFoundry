using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

// The environment model as virtual tables, computed in memory from the loaded metadata: extension code reads them with
// IDataContext.Query<T>() like any other table, and they use ordinary table permissions (the PAGE INSPECTION set).

/// <summary>What kind of table a <see cref="TableInformation"/> row describes.</summary>
public enum TableInformationKind
{
    Normal,
    Virtual,
    [Caption("Table extension")] TableExtension,
    Setup,
    Query,
}

/// <summary>How a <see cref="FieldInformation"/> field gets its value.</summary>
public enum FieldInformationClass
{
    Normal,
    FlowField,
    FlowFilter,
    [Caption("Page variable")] PageVariable,
    Computed,
}

/// <summary>
/// A model table, with its row count and PostgreSQL size (estimates: the table is not scanned). The estimates are filled in
/// on the *Table Information* page; read from code they are empty.
/// </summary>
[Table("table_information", Type = TableType.Virtual), Caption("Table Information")]
public class TableInformation : TableEntity
{
    /// <summary><c>schema.table</c>: the table name as used in permissions.</summary>
    [Key, MaxLength(130), Field("table_name"), Caption("Table")]
    public string TableName { get; set; } = string.Empty;

    [MaxLength(250), Field("caption"), Caption("Caption")]
    public string TableCaption { get; set; } = string.Empty;

    [MaxLength(200), Field("extension_name"), Caption("Extension")]
    public string ExtensionName { get; set; } = string.Empty;

    [MaxLength(100), Field("extension_id"), Caption("Extension ID")]
    public string ExtensionId { get; set; } = string.Empty;

    [Field("kind"), Caption("Type")]
    public TableInformationKind Kind { get; set; }

    [Field("per_company"), Caption("Per company")]
    public bool PerCompany { get; set; }

    [Field("field_count"), Caption("Fields")]
    public int FieldCount { get; set; }

    /// <summary>Rows according to PostgreSQL statistics (<c>pg_class.reltuples</c>); empty if the table has not been analyzed yet.</summary>
    [Field("records"), Caption("Records (approx.)")]
    public long? Records { get; set; }

    /// <summary>Data and indexes, in KB (<c>pg_total_relation_size</c>).</summary>
    [Field("size_kb"), Caption("Size (KB)")]
    public long? SizeKb { get; set; }

    [MaxLength(20), Field("obsolete"), Caption("Obsolete")]
    public string? Obsolete { get; set; }
}

/// <summary>A field of a model table, including those added by its table extensions.</summary>
[Table("field", Type = TableType.Virtual), Caption("Field")]
public class FieldInformation : TableEntity
{
    [Key, MaxLength(130), Field("table_name"), Caption("Table")]
    public string TableName { get; set; } = string.Empty;

    /// <summary>The field key used in filters and sorting: the property, or <c>Class.Property</c> when a table extension adds it.</summary>
    [Key, MaxLength(200), Field("field_key"), Caption("Field")]
    public string FieldKey { get; set; } = string.Empty;

    /// <summary>The physical column name; empty for fields without a column (computed, FlowFilter).</summary>
    [MaxLength(63), Field("column_name"), Caption("Column")]
    public string ColumnName { get; set; } = string.Empty;

    [MaxLength(250), Field("caption"), Caption("Caption")]
    public string FieldCaption { get; set; } = string.Empty;

    [MaxLength(100), Field("data_type"), Caption("Type")]
    public string DataType { get; set; } = string.Empty;

    [Field("length"), Caption("Length")]
    public int? Length { get; set; }

    [Field("class"), Caption("Class")]
    public FieldInformationClass FieldClass { get; set; }

    [Field("is_key"), Caption("Key")]
    public bool IsKey { get; set; }

    [Field("required"), Caption("Required")]
    public bool Required { get; set; }

    [Field("system"), Caption("System")]
    public bool IsSystem { get; set; }

    [MaxLength(130), Field("relation"), Caption("Relation")]
    public string? Relation { get; set; }

    [MaxLength(20), Field("obsolete"), Caption("Obsolete")]
    public string? Obsolete { get; set; }

    [MaxLength(200), Field("extension_name"), Caption("Extension")]
    public string ExtensionName { get; set; } = string.Empty;
}

/// <summary>A model page, with the page extensions that modify it.</summary>
[Table("page_information", Type = TableType.Virtual), Caption("Page Information")]
public class PageInformation : TableEntity
{
    /// <summary>The page class name: the page name as used in permissions.</summary>
    [Key, MaxLength(300), Field("page_name"), Caption("Page")]
    public string PageName { get; set; } = string.Empty;

    [MaxLength(250), Field("caption"), Caption("Caption")]
    public string PageCaption { get; set; } = string.Empty;

    [Field("kind"), Caption("Type")]
    public PageKind Kind { get; set; }

    [MaxLength(130), Field("table_name"), Caption("Table")]
    public string TableName { get; set; } = string.Empty;

    [MaxLength(200), Field("extension_name"), Caption("Extension")]
    public string ExtensionName { get; set; } = string.Empty;

    /// <summary>The built-in usage category or the caption of the extension's own one; empty if the page is not searchable.</summary>
    [MaxLength(100), Field("category"), Caption("Usage category")]
    public string Category { get; set; } = string.Empty;

    [Field("action_count"), Caption("Actions")]
    public int ActionCount { get; set; }

    /// <summary>The page extensions (<c>[ExtendsPage]</c>) that add fields or actions to it, as <c>Extension (Class)</c>, comma-separated.</summary>
    [MaxLength(2000), Field("extended_by"), Caption("Extended by")]
    public string ExtendedBy { get; set; } = string.Empty;
}
