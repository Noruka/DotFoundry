using ClosedXML.Excel;
using DotFoundry.Metadata;
using DotFoundry.Reports;
using DotFoundry.Runtime.Reports;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Reporting;

/// <summary>
/// Renders a report to Excel with ClosedXML: one sheet per item declared with <c>ExcelLayout</c> (or one per dataset item
/// by default), each cell holding its real type (number, date, boolean), bold header, autofilter, frozen first row and,
/// if requested, a totals row with <c>SUBTOTAL</c>, which honors the filter.
/// </summary>
public sealed class ExcelReportRenderer : IReportRenderer
{
    public ReportFormat Format => ReportFormat.Excel;

    public string Extension => "xlsx";

    public string ContentType => ExcelCells.ContentType;

    public byte[] Render(ReportData data)
    {
        using var workbook = new XLWorkbook();
        workbook.Properties.Title = data.Report.Caption;
        workbook.Properties.Author = data.UserName;
        var sheets = data.Report.Excel.IsDefault ? DefaultSheets(data.Report) : data.Report.Excel.Sheets.Select(s => (s, Name: ReportValues.Literal(data.Report, s.Name)));
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (sheet, name) in sheets)
        {
            if (data.Report.FindItem(sheet.EntityType) is not { } item) continue;
            var columns = (sheet.Columns.Count > 0
                    ? sheet.Columns.Select(c => (Column: ReportData.Resolve(item, c.Column), c.CaptionKey))
                    : item.Columns.Select(c => (Column: (ReportColumnMetadata?)c, CaptionKey: (string?)null)))
                .Where(c => c.Column is not null).Select(c => (Column: c.Column!, c.CaptionKey)).ToList();
            Sheet(workbook.AddWorksheet(ExcelCells.UniqueSheetName(name, names)), data, item, columns, sheet.Totals);
        }
        if (workbook.Worksheets.Count == 0)
            workbook.AddWorksheet(ExcelCells.UniqueSheetName(data.Report.Caption, names));
        return ExcelCells.Save(workbook);
    }

    /// <summary>
    /// One sheet per dataset item with its columns, preceded by each parent's key (so each sheet stands on its own and can
    /// be matched against its parent's).
    /// </summary>
    private static IEnumerable<(ExcelSheetLayout Sheet, string Name)> DefaultSheets(ReportMetadata report)
    {
        foreach (var item in report.AllItems)
        {
            var parents = item.SelfAndAncestors.Skip(1).Reverse()
                .SelectMany(p => p.Table.BusinessKey.Select(k => new ExcelColumnLayout(new ReportColumnRef(p.Table.ClrType, k.Property, null), null)));
            var own = item.Columns.Select(c => new ExcelColumnLayout(c.Field is { } f ? new ReportColumnRef(item.Table.ClrType, f.Property, null) : ReportColumnRef.Named(item.Table.ClrType, c.Computed!.Name), null));
            yield return (new ExcelSheetLayout(item.Caption, item.Table.ClrType, [.. parents, .. own], false), item.Caption);
        }
    }

    private static void Sheet(IXLWorksheet sheet, ReportData data, ReportItemMetadata item, List<(ReportColumnMetadata Column, string? CaptionKey)> columns, bool totals)
    {
        var widths = new int[columns.Count];
        for (var i = 0; i < columns.Count; i++)
        {
            var (column, captionKey) = columns[i];
            // A parent column is prefixed with its item ("Customer No." on the entries sheet).
            var caption = ReportValues.Caption(column, captionKey);
            if (captionKey is null && column.Item != item && column.Field is not null)
                caption = $"{column.Item.Caption} {caption}";
            var cell = sheet.Cell(1, i + 1);
            cell.Value = caption;
            widths[i] = caption.Length;
        }
        ExcelCells.StyleHeader(sheet.Range(1, 1, 1, Math.Max(1, columns.Count)));

        var r = 2;
        foreach (var row in data.AllRowsOf(item))
        {
            for (var i = 0; i < columns.Count; i++)
            {
                var (column, _) = columns[i];
                var value = row.ValueOf(column);
                var cell = sheet.Cell(r, i + 1);
                ExcelCells.Set(cell, value is Enum ? ReportValues.Text(column, value) : value, () => NumberFormat(column));
                widths[i] = Math.Max(widths[i], Math.Min(ExcelCells.MaxWidth, ReportValues.Text(column, value).Length));
            }
            r++;
        }
        var last = r - 1;

        if (totals && columns.Count > 0)
        {
            var labelled = false;
            for (var i = 0; i < columns.Count; i++)
            {
                var cell = sheet.Cell(r, i + 1);
                if (ReportValues.IsNumeric(columns[i].Column.ValueType))
                {
                    var letter = sheet.Column(i + 1).ColumnLetter();
                    cell.FormulaA1 = last >= 2 ? $"SUBTOTAL(9,{letter}2:{letter}{last})" : "0";
                    cell.Style.NumberFormat.Format = NumberFormat(columns[i].Column);
                }
                else if (!labelled)
                {
                    cell.Value = T("Total");
                    labelled = true;
                }
                cell.Style.Font.Bold = true;
                cell.Style.Border.TopBorder = XLBorderStyleValues.Thin;
            }
        }

        if (columns.Count > 0)
            ExcelCells.Arrange(sheet, last, widths);
    }

    /// <summary>The Excel number format: the <c>[DecimalPlaces]</c> decimals, two for an amount and none for an integer.</summary>
    private static string NumberFormat(ReportColumnMetadata column)
    {
        var type = Nullable.GetUnderlyingType(column.ValueType) ?? column.ValueType;
        var decimals = column.Field?.DecimalPlaces?.Max ?? (type == typeof(decimal) || type == typeof(double) || type == typeof(float) ? 2 : 0);
        return ExcelCells.NumberFormat(decimals);
    }
}
