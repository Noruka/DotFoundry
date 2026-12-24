using ClosedXML.Excel;
using DotFoundry.Runtime.Excel;
using DotFoundry.Runtime.Reports;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Reporting;

/// <summary>
/// List Excel workbooks with ClosedXML: one sheet with the view (typed cells, bold header, autofilter, frozen first row)
/// and a hidden <c>_dotfoundry</c> sheet with each column's table, page and field, so the exported file works as an
/// import template even if captions or the language change.
/// </summary>
public sealed class ExcelListWorkbook : IExcelWorkbook
{
    /// <summary>The hidden sheet that records where each column comes from.</summary>
    public const string MetadataSheet = "_dotfoundry";

    public string ContentType => ExcelCells.ContentType;

    public byte[] Write(ExcelSheet sheet)
    {
        using var workbook = new XLWorkbook();
        workbook.Properties.Title = sheet.Title;
        var data = workbook.AddWorksheet(SheetName(sheet.Title));
        var widths = new int[sheet.Columns.Count];
        for (var i = 0; i < sheet.Columns.Count; i++)
        {
            data.Cell(1, i + 1).Value = sheet.Columns[i].Caption;
            widths[i] = sheet.Columns[i].Caption.Length;
        }
        var r = 2;
        foreach (var row in sheet.Rows)
        {
            for (var i = 0; i < sheet.Columns.Count; i++)
            {
                var field = sheet.Columns[i].Field;
                var value = ExcelValues.ToCell(field, field.GetValue(row));
                ExcelCells.Set(data.Cell(r, i + 1), value, () => ExcelCells.NumberFormat(field.DecimalPlaces?.Max ?? (value is decimal or double or float ? 2 : 0)));
                widths[i] = Math.Max(widths[i], Math.Min(ExcelCells.MaxWidth, ReportValues.Text(value).Length));
            }
            r++;
        }
        if (sheet.Columns.Count > 0)
        {
            ExcelCells.StyleHeader(data.Range(1, 1, 1, sheet.Columns.Count));
            ExcelCells.Arrange(data, r - 1, widths);
        }

        var meta = workbook.AddWorksheet(MetadataSheet);
        meta.Cell(1, 1).Value = "table";
        meta.Cell(1, 2).Value = sheet.Table.QualifiedName;
        meta.Cell(2, 1).Value = "page";
        meta.Cell(2, 2).Value = sheet.Page ?? string.Empty;
        meta.Cell(3, 1).Value = "version";
        meta.Cell(3, 2).Value = 1;
        meta.Cell(5, 1).Value = "column";
        meta.Cell(5, 2).Value = "field";
        for (var i = 0; i < sheet.Columns.Count; i++)
        {
            meta.Cell(6 + i, 1).Value = sheet.Columns[i].Caption;
            meta.Cell(6 + i, 2).Value = sheet.Columns[i].Field.Key;
        }
        meta.Visibility = XLWorksheetVisibility.VeryHidden;
        data.SetTabActive();

        return ExcelCells.Save(workbook);
    }

    public ExcelReadSheet Read(byte[] content)
    {
        using var workbook = Open(content);
        var data = DataSheet(workbook);
        var last = data.LastColumnUsed()?.ColumnNumber() ?? 0;
        var headers = new List<string>();
        for (var c = 1; c <= last; c++)
            headers.Add(data.Cell(1, c).GetFormattedString());
        while (headers.Count > 0 && string.IsNullOrWhiteSpace(headers[^1])) headers.RemoveAt(headers.Count - 1);
        if (headers.Count == 0)
            throw new PlatformException(T("The first row of the file must have the column headers."));

        string? table = null, page = null;
        var keys = new List<string?>();
        if (workbook.Worksheets.FirstOrDefault(w => w.Name == MetadataSheet) is { } meta && meta.Cell(1, 1).GetString() == "table")
        {
            table = Blank(meta.Cell(1, 2).GetString());
            page = Blank(meta.Cell(2, 2).GetString());
            // Columns are matched by their export header, so it still works if the user moved or removed columns.
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var r = 6; !meta.Cell(r, 1).IsEmpty(); r++)
                fields.TryAdd(meta.Cell(r, 1).GetString(), meta.Cell(r, 2).GetString());
            keys.AddRange(headers.Select(h => fields.GetValueOrDefault(h)));
        }

        var rows = new List<ExcelReadRow>();
        var lastRow = data.LastRowUsed()?.RowNumber() ?? 1;
        for (var r = 2; r <= lastRow; r++)
        {
            var values = new object?[headers.Count];
            for (var c = 0; c < headers.Count; c++)
                values[c] = Value(data.Cell(r, c + 1));
            rows.Add(new ExcelReadRow(r, values));
        }
        return new ExcelReadSheet(table, page, headers, keys, rows);
    }

    public byte[] WithErrors(byte[] content, IReadOnlyDictionary<int, string> errors)
    {
        using var workbook = Open(content);
        var data = DataSheet(workbook);
        var last = data.LastColumnUsed()?.ColumnNumber() ?? 0;
        // A previous import already added its "Error" column: reuse it.
        var column = last > 0 && data.Cell(1, last).GetString() == T("Error") ? last : last + 1;
        data.Cell(1, column).Value = T("Error");
        data.Cell(1, column).Style.Font.Bold = true;
        data.Cell(1, column).Style.Font.FontColor = XLColor.FromArgb(185, 28, 28);
        var lastRow = data.LastRowUsed()?.RowNumber() ?? 1;
        for (var r = 2; r <= lastRow; r++)
        {
            var cell = data.Cell(r, column);
            cell.Clear(XLClearOptions.Contents);
            if (!errors.TryGetValue(r, out var message)) continue;
            cell.Value = message;
            cell.Style.Font.FontColor = XLColor.FromArgb(185, 28, 28);
        }
        data.Column(column).Width = ExcelCells.MaxWidth;
        return ExcelCells.Save(workbook);
    }

    private static XLWorkbook Open(byte[] content)
    {
        try
        {
            return new XLWorkbook(new MemoryStream(content, writable: false));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new PlatformException(T("The file is not an Excel workbook (.xlsx)."));
        }
    }

    /// <summary>The data sheet: the first visible one that is not <c>_dotfoundry</c>.</summary>
    private static IXLWorksheet DataSheet(XLWorkbook workbook)
        => workbook.Worksheets.FirstOrDefault(w => w.Name != MetadataSheet && w.Visibility == XLWorksheetVisibility.Visible)
            ?? throw new PlatformException(T("The workbook has no sheet with data."));

    private static object? Value(IXLCell cell)
    {
        var value = cell.Value;
        return value.Type switch
        {
            XLDataType.Blank => null,
            XLDataType.Boolean => value.GetBoolean(),
            XLDataType.Number => value.GetNumber(),
            XLDataType.DateTime => value.GetDateTime(),
            XLDataType.TimeSpan => value.GetTimeSpan(),
            XLDataType.Error => null,
            _ => value.GetText(),
        };
    }

    private static string? Blank(string text) => string.IsNullOrWhiteSpace(text) ? null : text;

    private static string SheetName(string title) => ExcelCells.SheetName(title) is var name && name == MetadataSheet ? "Sheet" : name;
}
