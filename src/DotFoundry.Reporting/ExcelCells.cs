using ClosedXML.Excel;
using DotFoundry.Runtime.Reports;

namespace DotFoundry.Reporting;

/// <summary>How a sheet looks and how a value goes into a cell, the same in a report and in an exported list.</summary>
internal static class ExcelCells
{
    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>Maximum column width, in characters.</summary>
    public const int MaxWidth = 60;

    private const int MaxSheetName = 31;

    /// <summary>
    /// The value with its real type, so Excel can filter and add it up; a number takes <paramref name="numberFormat"/>.
    /// </summary>
    public static void Set(IXLCell cell, object? value, Func<string> numberFormat)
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
            cell.Style.NumberFormat.Format = numberFormat();
            return;
        }
        cell.Value = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    }

    /// <summary>The Excel number format with a fixed number of decimals.</summary>
    public static string NumberFormat(int decimals) => decimals == 0 ? "#,##0" : "#,##0." + new string('0', decimals);

    public static void StyleHeader(IXLRange header)
    {
        header.Style.Font.Bold = true;
        header.Style.Fill.BackgroundColor = XLColor.FromArgb(241, 245, 249);
        header.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
    }

    /// <summary>Autofilter over the rows, a frozen header and each column as wide as its longest text.</summary>
    public static void Arrange(IXLWorksheet sheet, int lastRow, int[] widths)
    {
        sheet.Range(1, 1, Math.Max(1, lastRow), widths.Length).SetAutoFilter();
        sheet.SheetView.FreezeRows(1);
        for (var i = 0; i < widths.Length; i++)
            sheet.Column(i + 1).Width = Math.Clamp(widths[i] + 2, 8, MaxWidth + 2);
    }

    /// <summary>A valid sheet name: 31 characters, without <c>[ ] : * ? / \</c>.</summary>
    public static string SheetName(string name)
    {
        var clean = new string([.. name.Select(c => "[]:*?/\\".Contains(c) ? ' ' : c)]).Trim();
        if (clean.Length == 0) clean = "Sheet";
        return clean.Length > MaxSheetName ? clean[..MaxSheetName] : clean;
    }

    /// <summary>A valid sheet name that is not in <paramref name="taken"/> yet; it is added to it.</summary>
    public static string UniqueSheetName(string name, HashSet<string> taken)
    {
        var clean = SheetName(name);
        var candidate = clean;
        for (var i = 2; !taken.Add(candidate); i++)
        {
            var suffix = $" ({i})";
            candidate = (clean.Length + suffix.Length > MaxSheetName ? clean[..(MaxSheetName - suffix.Length)] : clean) + suffix;
        }
        return candidate;
    }

    public static byte[] Save(XLWorkbook workbook)
    {
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }
}
