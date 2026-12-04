using ClosedXML.Excel;
using DotFoundry.Runtime.Excel;
using DotFoundry.Runtime.Reports;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Reporting;

/// <summary>
/// Los libros de Excel de las listas con ClosedXML (20/11/2026): una hoja con la vista (celdas con su tipo, cabecera en
/// negrita, autofiltro, primera fila fija) y una hoja oculta <c>_dotfoundry</c> con la tabla, la página y el campo de cada columna,
/// para que el archivo exportado sirva de plantilla de importación aunque cambien los captions o el idioma.
/// </summary>
public sealed class ExcelListWorkbook : IExcelWorkbook
{
    /// <summary>La hoja oculta con lo que dice de dónde sale cada columna.</summary>
    public const string MetadataSheet = "_dotfoundry";

    private const int MaxWidth = 60;

    public string ContentType => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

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
                Set(data.Cell(r, i + 1), value, field.DecimalPlaces?.Max);
                widths[i] = Math.Max(widths[i], Math.Min(MaxWidth, ReportValues.Text(value).Length));
            }
            r++;
        }
        if (sheet.Columns.Count > 0)
        {
            var header = data.Range(1, 1, 1, sheet.Columns.Count);
            header.Style.Font.Bold = true;
            header.Style.Fill.BackgroundColor = XLColor.FromArgb(241, 245, 249);
            header.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
            data.Range(1, 1, Math.Max(1, r - 1), sheet.Columns.Count).SetAutoFilter();
            data.SheetView.FreezeRows(1);
            for (var i = 0; i < sheet.Columns.Count; i++)
                data.Column(i + 1).Width = Math.Clamp(widths[i] + 2, 8, MaxWidth + 2);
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

        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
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
            // Cada columna por su cabecera al exportar: si el usuario movió o quitó columnas, se empareja igual.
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
        // Una importación anterior ya dejó su columna «Error»: se reutiliza.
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
        data.Column(column).Width = MaxWidth;
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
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

    /// <summary>La hoja de los datos: la primera visible que no es <c>_dotfoundry</c>.</summary>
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

    private static void Set(IXLCell cell, object? value, int? decimals)
    {
        switch (value)
        {
            case null:
                return;
            case string text:
                cell.Value = text;
                return;
            case bool flag:
                cell.Value = flag;
                return;
            case DateOnly day:
                cell.Value = day.ToDateTime(TimeOnly.MinValue);
                cell.Style.NumberFormat.NumberFormatId = 14;
                return;
            case DateTime at:
                cell.Value = at;
                cell.Style.NumberFormat.NumberFormatId = 22;
                return;
            case DateTimeOffset at:
                cell.Value = at.ToLocalTime().DateTime;
                cell.Style.NumberFormat.NumberFormatId = 22;
                return;
            case TimeOnly time:
                cell.Value = time.ToTimeSpan();
                cell.Style.NumberFormat.Format = "hh:mm";
                return;
            case TimeSpan span:
                cell.Value = span;
                return;
        }
        if (ReportValues.Number(value) is { } number)
        {
            cell.Value = number;
            var places = decimals ?? (value is decimal or double or float ? 2 : 0);
            cell.Style.NumberFormat.Format = places == 0 ? "#,##0" : "#,##0." + new string('0', places);
            return;
        }
        cell.Value = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static string? Blank(string text) => string.IsNullOrWhiteSpace(text) ? null : text;

    /// <summary>Un nombre de hoja válido: 31 caracteres, sin <c>[ ] : * ? / \</c>.</summary>
    private static string SheetName(string name)
    {
        var clean = new string([.. name.Select(c => "[]:*?/\\".Contains(c) ? ' ' : c)]).Trim();
        if (clean.Length == 0 || clean == MetadataSheet) clean = "Sheet";
        return clean.Length > 31 ? clean[..31] : clean;
    }
}
