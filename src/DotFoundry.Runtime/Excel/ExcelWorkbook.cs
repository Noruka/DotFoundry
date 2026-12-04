using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Excel;

/// <summary>An export column: the field and its header (the page caption in the exporter's language).</summary>
public sealed record ExcelColumn(FieldMetadata Field, string Caption);

/// <summary>What is written to a workbook: one sheet with header and rows, plus the source table and page.</summary>
public sealed record ExcelSheet(string Title, TableMetadata Table, string? Page, IReadOnlyList<ExcelColumn> Columns, IReadOnlyList<TableEntity> Rows);

/// <summary>
/// What was read from a workbook: the first visible sheet (the data), its header and its rows with each cell's value
/// (<c>double</c>, <c>bool</c>, <c>DateTime</c>, <c>TimeSpan</c>, text or null). If the workbook comes from an export, the
/// hidden <c>_dotfoundry</c> sheet gives the table, the page and each column's field (<see cref="Keys"/>).
/// </summary>
public sealed record ExcelReadSheet(string? Table, string? Page, IReadOnlyList<string> Headers, IReadOnlyList<string?> Keys, IReadOnlyList<ExcelReadRow> Rows);

/// <summary>A row read: its sheet row number (the header is row 1) and each column's value.</summary>
public sealed record ExcelReadRow(int Number, IReadOnlyList<object?> Values);

/// <summary>
/// The Excel workbook engine for lists. The runtime does not reference the library: <c>DotFoundry.Reporting</c>
/// implements it with ClosedXML and <c>AddDotFoundryReporting</c> registers it; without it, lists do not offer Excel.
/// </summary>
public interface IExcelWorkbook
{
    string ContentType { get; }

    /// <summary>The workbook with the data sheet (typed cells, header, autofilter, frozen first row) and the hidden <c>_dotfoundry</c> sheet.</summary>
    byte[] Write(ExcelSheet sheet);

    /// <summary>Reads an <c>.xlsx</c>; throws <see cref="PlatformException"/> if it is not one or has no sheet with a header.</summary>
    ExcelReadSheet Read(byte[] content);

    /// <summary>The same workbook with an "Error" column on the data sheet holding each failed row's message (row number → text).</summary>
    byte[] WithErrors(byte[] content, IReadOnlyDictionary<int, string> errors);
}
