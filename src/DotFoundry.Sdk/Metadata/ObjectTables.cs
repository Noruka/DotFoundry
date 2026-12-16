using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>What kind of enum an <see cref="EnumInformation"/> row describes.</summary>
public enum EnumInformationKind
{
    /// <summary>A C# <c>enum</c>: a closed set of values.</summary>
    Enum,
    /// <summary>A C# <c>enum</c> with <c>[Flags]</c>: a value combines several.</summary>
    Flags,
    /// <summary>An <see cref="ExtensibleEnum{T}"/>: other extensions can add values.</summary>
    Extensible,
}

/// <summary>An enum used by the model's tables or declared as an extensible enum, with the values it has in this environment.</summary>
[Table("enum_information", Type = TableType.Virtual), Caption("Enum Information")]
public class EnumInformation : TableEntity
{
    /// <summary>The full name of the enum type.</summary>
    [Key, MaxLength(300), Field("enum_name"), Caption("Enum")]
    public string EnumName { get; set; } = string.Empty;

    /// <summary>The type name without namespace, as shown in <see cref="FieldInformation.DataType"/>.</summary>
    [MaxLength(200), Field("short_name"), Caption("Name")]
    public string ShortName { get; set; } = string.Empty;

    [Field("kind"), Caption("Type")]
    public EnumInformationKind Kind { get; set; }

    /// <summary>The extension that declares the type; for a type of the SDK or of .NET, its assembly name.</summary>
    [MaxLength(200), Field("extension_name"), Caption("Extension")]
    public string ExtensionName { get; set; } = string.Empty;

    [Field("value_count"), Caption("Values")]
    public int ValueCount { get; set; }

    /// <summary>The interfaces the values of an extensible enum implement (<c>[Implements]</c>), comma-separated.</summary>
    [MaxLength(1000), Field("interfaces"), Caption("Interfaces")]
    public string Interfaces { get; set; } = string.Empty;
}

/// <summary>A value of an enum in this environment, including the values other extensions add to an extensible enum.</summary>
[Table("enum_value_information", Type = TableType.Virtual), Caption("Enum Values")]
public class EnumValueInformation : TableEntity
{
    [Key, MaxLength(300), Field("enum_name"), Caption("Enum")]
    public string EnumName { get; set; } = string.Empty;

    /// <summary>The stored number: the integer of a C# <c>enum</c>, the ordinal of an extensible one.</summary>
    [Key, Field("ordinal"), Caption("Ordinal")]
    public long Ordinal { get; set; }

    [MaxLength(200), Field("value_name"), Caption("Name")]
    public string ValueName { get; set; } = string.Empty;

    [MaxLength(250), Field("caption"), Caption("Caption")]
    public string ValueCaption { get; set; } = string.Empty;

    [Field("style"), Caption("Style")]
    public FieldStyle Style { get; set; }

    [MaxLength(20), Field("obsolete"), Caption("Obsolete")]
    public string? Obsolete { get; set; }

    /// <summary>The extension that declares the value: for an extensible enum, the one that adds it.</summary>
    [MaxLength(200), Field("extension_name"), Caption("Extension")]
    public string ExtensionName { get; set; } = string.Empty;
}

/// <summary>A report of an installed extension.</summary>
[Table("report_information", Type = TableType.Virtual), Caption("Report Information")]
public class ReportInformation : TableEntity
{
    /// <summary>The report's name (<c>[Report(Name = …)]</c>), also its address.</summary>
    [Key, MaxLength(200), Field("report_name"), Caption("Report")]
    public string ReportName { get; set; } = string.Empty;

    [MaxLength(250), Field("caption"), Caption("Caption")]
    public string ReportCaption { get; set; } = string.Empty;

    /// <summary>The report class's full name: the report name as used in permissions.</summary>
    [MaxLength(300), Field("class_name"), Caption("Class")]
    public string ClassName { get; set; } = string.Empty;

    [MaxLength(200), Field("extension_name"), Caption("Extension")]
    public string ExtensionName { get; set; } = string.Empty;

    /// <summary>The built-in usage category or the caption of the extension's own one; empty if the report is not searchable.</summary>
    [MaxLength(100), Field("category"), Caption("Usage category")]
    public string Category { get; set; } = string.Empty;

    [Field("data_item_count"), Caption("Data items")]
    public int DataItemCount { get; set; }

    /// <summary>The tables of its dataset (<c>schema.table</c>), comma-separated, top-down.</summary>
    [MaxLength(2000), Field("tables"), Caption("Tables")]
    public string Tables { get; set; } = string.Empty;

    /// <summary>Whether it asks for options or filters before running.</summary>
    [Field("has_request"), Caption("Request page")]
    public bool HasRequest { get; set; }

    /// <summary>Always runs in the background (<c>[Report(Background = true)]</c>).</summary>
    [Field("background"), Caption("Background")]
    public bool Background { get; set; }
}

/// <summary>A declarative query of an installed extension (<c>QueryDefinition&lt;TRow&gt;</c>).</summary>
[Table("query_information", Type = TableType.Virtual), Caption("Query Information")]
public class QueryInformation : TableEntity
{
    /// <summary>The query row's table, <c>schema.table</c>: the name read permission is checked on.</summary>
    [Key, MaxLength(130), Field("query_name"), Caption("Query")]
    public string QueryName { get; set; } = string.Empty;

    [MaxLength(250), Field("caption"), Caption("Caption")]
    public string QueryCaption { get; set; } = string.Empty;

    [MaxLength(200), Field("extension_name"), Caption("Extension")]
    public string ExtensionName { get; set; } = string.Empty;

    [Field("data_item_count"), Caption("Data items")]
    public int DataItemCount { get; set; }

    [Field("column_count"), Caption("Columns")]
    public int ColumnCount { get; set; }

    /// <summary>Whether it groups (some column is a total).</summary>
    [Field("grouped"), Caption("Grouped")]
    public bool Grouped { get; set; }

    /// <summary>The row limit (<c>Top</c>), or empty.</summary>
    [Field("top"), Caption("Top")]
    public int? Top { get; set; }

    /// <summary>The tables it reads (<c>schema.table</c>), comma-separated: reading the query requires reading each of them.</summary>
    [MaxLength(2000), Field("sources"), Caption("Tables")]
    public string Sources { get; set; } = string.Empty;
}

/// <summary>An action of a page, including those page extensions add.</summary>
[Table("page_action_information", Type = TableType.Virtual), Caption("Page Actions")]
public class PageActionInformation : TableEntity
{
    /// <summary>The page class's full name, as in <see cref="PageInformation.PageName"/>.</summary>
    [Key, MaxLength(300), Field("page_name"), Caption("Page")]
    public string PageName { get; set; } = string.Empty;

    /// <summary>The action's name: its method's name.</summary>
    [Key, MaxLength(200), Field("action_name"), Caption("Action")]
    public string ActionName { get; set; } = string.Empty;

    [MaxLength(250), Field("caption"), Caption("Caption")]
    public string ActionCaption { get; set; } = string.Empty;

    [Field("area"), Caption("Area")]
    public ActionArea Area { get; set; }

    [Field("scope"), Caption("Scope")]
    public ActionScope Scope { get; set; }

    [Field("promoted"), Caption("Promoted")]
    public bool Promoted { get; set; }

    [MaxLength(250), Field("action_group"), Caption("Group")]
    public string? Group { get; set; }

    /// <summary>The permission on the page's table it checks: the declared one or its area's default.</summary>
    [MaxLength(50), Field("permission"), Caption("Permission")]
    public string Permission { get; set; } = string.Empty;

    /// <summary>Whether it asks for confirmation before running.</summary>
    [Field("confirm"), Caption("Confirmation")]
    public bool Confirm { get; set; }

    /// <summary>Whether a page extension (<c>[ExtendsPage]</c>) adds it.</summary>
    [Field("page_extension"), Caption("From page extension")]
    public bool FromPageExtension { get; set; }

    /// <summary>The extension that declares the action.</summary>
    [MaxLength(200), Field("extension_name"), Caption("Extension")]
    public string ExtensionName { get; set; } = string.Empty;
}

/// <summary>An extension loaded in this environment, the platform's own included.</summary>
[Table("extension_information", Type = TableType.Virtual), Caption("Extension Information")]
public class ExtensionInformation : TableEntity
{
    [Key, MaxLength(100), Field("extension_id"), Caption("Extension ID")]
    public string ExtensionId { get; set; } = string.Empty;

    [MaxLength(200), Field("extension_name"), Caption("Name")]
    public string ExtensionName { get; set; } = string.Empty;

    [MaxLength(50), Field("version"), Caption("Version")]
    public string Version { get; set; } = string.Empty;

    /// <summary>The PostgreSQL schema of its tables.</summary>
    [MaxLength(63), Field("schema_name"), Caption("Schema")]
    public string SchemaName { get; set; } = string.Empty;

    /// <summary>The extensions it depends on, as declared (<c>id&gt;=version</c>), comma-separated.</summary>
    [MaxLength(2000), Field("dependencies"), Caption("Dependencies")]
    public string Dependencies { get; set; } = string.Empty;

    [Field("table_count"), Caption("Tables")]
    public int TableCount { get; set; }

    [Field("page_count"), Caption("Pages")]
    public int PageCount { get; set; }

    [Field("report_count"), Caption("Reports")]
    public int ReportCount { get; set; }

    [Field("query_count"), Caption("Queries")]
    public int QueryCount { get; set; }
}
