using DotFoundry.Tables;

namespace DotFoundry.Files;

/// <summary>
/// Exports table rows to Excel from code, the same as a list's "Export to Excel": an action gets it through injection
/// and delivers the file with <c>ActionContext.Download</c> or stores it with <see cref="IFileStorage"/>. Reads with the
/// caller's permissions; each cell keeps its type (number, date, boolean), enums use their caption, and a hidden
/// <c>_dotfoundry</c> sheet records the table and field of each column, so the file works as an "Import from Excel" template.
/// </summary>
public interface IExcelExport
{
    /// <summary>
    /// The rows of <typeparamref name="T"/> matching <paramref name="filters"/> (property → filter in filter syntax,
    /// <c>["Blocked"] = "No"</c>) with the given <paramref name="columns"/> (property names, or <c>Extension.Property</c>
    /// for a table extension field). Without columns, those of the table's first list or, if it has none, its fields.
    /// Throws if there are more rows than an immediate export allows.
    /// </summary>
    Task<ExcelFile> ExportAsync<T>(IReadOnlyDictionary<string, string>? filters = null, IReadOnlyList<string>? columns = null, CancellationToken cancellationToken = default)
        where T : TableEntity;
}

/// <summary>A generated Excel workbook: file name, type, content and row count.</summary>
public sealed record ExcelFile(string FileName, string ContentType, byte[] Content, int Rows);
