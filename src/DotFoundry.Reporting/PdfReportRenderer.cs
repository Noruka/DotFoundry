using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using DotFoundry.Metadata;
using DotFoundry.Reports;
using DotFoundry.Runtime.Reports;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Reporting;

/// <summary>
/// Pinta un informe en PDF con MigraDoc (13/11/2026): traduce el diseño declarado con <c>PdfLayout</c> (o el de por
/// defecto, a partir del dataset) a un documento de MigraDoc y lo renderiza con PDFsharp, con la fuente Inter incrustada
/// (<see cref="InterFontResolver"/>). Nada aquí depende de la UI.
/// </summary>
public sealed class PdfReportRenderer : IReportRenderer
{
    /// <summary>Cuántas columnas lleva como mucho una tabla del diseño por defecto (el Excel las lleva todas).</summary>
    public const int DefaultMaxColumns = 8;

    private static readonly Color Muted = Color.FromRgb(100, 116, 139);
    private static readonly Color Rule = Color.FromRgb(203, 213, 225);
    private static readonly Color HeaderFill = Color.FromRgb(241, 245, 249);
    private static readonly Color GroupFill = Color.FromRgb(248, 250, 252);

    public PdfReportRenderer() => InterFontResolver.Install();

    public ReportFormat Format => ReportFormat.Pdf;

    public string Extension => "pdf";

    public string ContentType => "application/pdf";

    public byte[] Render(ReportData data)
    {
        var layout = data.Report.Pdf.IsDefault ? DefaultLayout(data.Report) : data.Report.Pdf;
        var document = new Document();
        document.Info.Title = data.Report.Caption;
        document.Info.Author = data.UserName;
        Styles(document);

        var section = document.AddSection();
        var (width, height) = PaperSize(layout.Paper);
        section.PageSetup.PageWidth = Unit.FromMillimeter(layout.Orientation == ReportOrientation.Landscape ? height : width);
        section.PageSetup.PageHeight = Unit.FromMillimeter(layout.Orientation == ReportOrientation.Landscape ? width : height);
        var margin = Unit.FromMillimeter(layout.MarginMm);
        section.PageSetup.LeftMargin = section.PageSetup.RightMargin = margin;
        section.PageSetup.TopMargin = Unit.FromMillimeter(layout.MarginMm + (layout.Header.Count > 0 ? 10 : 0));
        section.PageSetup.BottomMargin = Unit.FromMillimeter(layout.MarginMm + (layout.Footer.Count > 0 ? 8 : 0));
        section.PageSetup.HeaderDistance = section.PageSetup.FooterDistance = margin;
        var available = (layout.Orientation == ReportOrientation.Landscape ? height : width) - 2 * layout.MarginMm;

        var context = new Context(data, available, section);
        Band(context, section.Headers.Primary, layout.Header);
        Band(context, section.Footers.Primary, layout.Footer);
        Elements(context, layout.Body, null, null, section);

        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        using var output = new MemoryStream();
        renderer.PdfDocument.Save(output, false);
        return output.ToArray();
    }

    /// <summary>
    /// El diseño por defecto: el título, la empresa y la fecha, los filtros aplicados y, por cada nivel de primer orden, una
    /// tabla (si no tiene hijos) o una sección por fila con sus campos y lo de sus hijos. Número de página al pie.
    /// </summary>
    public static PdfDocumentLayout DefaultLayout(ReportMetadata report)
    {
        var body = new List<PdfElement>
        {
            new PdfTextElement(null, (scope, _) => report.Caption, PdfTextStyle.Title),
            new PdfTextElement(null, (scope, _) => string.Join(" · ", new[] { scope.CompanyName, ReportValues.Text(scope.Now) }.Where(t => !string.IsNullOrEmpty(t))), PdfTextStyle.Small),
            new PdfDefaultFiltersElement(),
            new PdfSpacerElement(3),
        };
        foreach (var item in report.Items)
            body.AddRange(DefaultLevel(item));
        return new PdfDocumentLayout(ReportPaperSize.A4, ReportOrientation.Portrait, 15, [], [new PdfPageNumberElement()], body, false);
    }

    private static IEnumerable<PdfElement> DefaultLevel(ReportItemMetadata item)
    {
        var columns = item.Columns.Take(DefaultMaxColumns).Select(c => new PdfColumnLayout(Ref(c), null, null, false, null)).ToList();
        if (item.Children.Count == 0)
        {
            yield return new PdfTextElement(null, (_, _) => item.Caption, PdfTextStyle.Subheading);
            yield return new PdfTableElement(item.Table.ClrType, columns, null, true);
            yield return new PdfSpacerElement(4);
            yield break;
        }
        var key = item.Table.BusinessKey.ToList();
        var body = new List<PdfElement>
        {
            new PdfTextElement(null, (_, row) => $"{item.Caption} {string.Join(" · ", key.Select(k => ReportValues.Text(k.GetValue(row!))))}", PdfTextStyle.Heading),
            new PdfFieldsElement(item.Table.ClrType, [.. item.Columns.Where(c => c.Field is null || !key.Contains(c.Field)).Select(Ref)]),
            new PdfSpacerElement(2),
        };
        foreach (var child in item.Children)
            body.AddRange(DefaultLevel(child));
        yield return new PdfForEachElement(item.Table.ClrType, body, false);
    }

    private static ReportColumnRef Ref(ReportColumnMetadata column)
        => column.Field is { } field ? new ReportColumnRef(column.Item.Table.ClrType, field.Property, null) : ReportColumnRef.Named(column.Item.Table.ClrType, column.Computed!.Name);

    private sealed record Context(ReportData Data, double AvailableMm, Section Section);

    private static void Styles(Document document)
    {
        var normal = document.Styles[StyleNames.Normal]!;
        normal.Font.Name = InterFontResolver.Family;
        normal.Font.Size = 9;
        normal.ParagraphFormat.SpaceAfter = Unit.FromPoint(2);
        Style(document, nameof(PdfTextStyle.Title), 16, bold: true, spaceAfter: 2);
        Style(document, nameof(PdfTextStyle.Heading), 12, bold: true, spaceAfter: 3, spaceBefore: 6);
        Style(document, nameof(PdfTextStyle.Subheading), 10, bold: true, spaceAfter: 2, spaceBefore: 4);
        Style(document, nameof(PdfTextStyle.Small), 7.5, color: Muted);
        Style(document, nameof(PdfTextStyle.Bold), 9, bold: true);
        Style(document, "Cell", 8.5, spaceAfter: 0);
    }

    private static void Style(Document document, string name, double size, bool bold = false, double spaceAfter = 2, double spaceBefore = 0, Color? color = null)
    {
        var style = document.Styles.AddStyle(name, StyleNames.Normal);
        style.Font.Size = size;
        style.Font.Bold = bold;
        if (color is { } c) style.Font.Color = c;
        style.ParagraphFormat.SpaceAfter = Unit.FromPoint(spaceAfter);
        style.ParagraphFormat.SpaceBefore = Unit.FromPoint(spaceBefore);
    }

    private static (double Width, double Height) PaperSize(ReportPaperSize paper) => paper switch
    {
        ReportPaperSize.A3 => (297, 420),
        ReportPaperSize.Letter => (215.9, 279.4),
        ReportPaperSize.Legal => (215.9, 355.6),
        _ => (210, 297),
    };

    private static void Band(Context context, HeaderFooter band, IReadOnlyList<PdfElement> elements)
    {
        foreach (var element in elements)
        {
            switch (element)
            {
                case PdfPageNumberElement:
                    var paragraph = band.AddParagraph();
                    paragraph.Style = nameof(PdfTextStyle.Small);
                    paragraph.Format.Alignment = ParagraphAlignment.Right;
                    PageNumbers(paragraph);
                    break;
                case PdfLineElement:
                    var line = band.AddParagraph();
                    line.Format.Borders.Bottom.Width = Unit.FromPoint(0.5);
                    line.Format.Borders.Bottom.Color = Rule;
                    break;
                case PdfTextElement text:
                    var p = band.AddParagraph(Text(context, text, null) ?? string.Empty);
                    p.Style = text.Style.ToString();
                    break;
            }
        }
    }

    /// <summary>«Página N de M» en el idioma del informe: el texto traducido con los dos números como campos de página.</summary>
    private static void PageNumbers(Paragraph paragraph)
    {
        var format = T("Page {0} of {1}");
        var i = 0;
        while (i < format.Length)
        {
            var next = format.IndexOf('{', i);
            if (next < 0 || next + 2 >= format.Length || format[next + 2] != '}')
            {
                paragraph.AddText(format[i..]);
                break;
            }
            if (next > i) paragraph.AddText(format[i..next]);
            if (format[next + 1] == '0') paragraph.AddPageField(); else paragraph.AddNumPagesField();
            i = next + 3;
        }
    }

    private static string? Text(Context context, PdfTextElement text, ReportRow? row)
    {
        if (text.Literal is { } literal)
            return ReportValues.Literal(context.Data.Report, literal);
        context.Data.Current = row;
        try
        {
            return text.Dynamic!(context.Data.Scope, row?.Entity);
        }
        finally
        {
            context.Data.Current = null;
        }
    }

    /// <summary>Los elementos de un cuerpo con el nivel y la fila en curso (null en el cuerpo del documento).</summary>
    private static void Elements(Context context, IReadOnlyList<PdfElement> elements, ReportItemMetadata? level, ReportRow? row, Section section)
    {
        foreach (var element in elements)
        {
            switch (element)
            {
                case PdfTextElement text:
                    var content = Text(context, text, row);
                    if (!string.IsNullOrEmpty(content))
                        section.AddParagraph(content).Style = text.Style.ToString();
                    break;
                case PdfDefaultFiltersElement:
                    foreach (var filter in context.Data.AppliedFilters())
                        section.AddParagraph(filter).Style = nameof(PdfTextStyle.Small);
                    break;
                case PdfFieldsElement fields when level is not null && row is not null:
                    Fields(context, fields, level, row, section);
                    break;
                case PdfTableElement table when context.Data.Report.FindItem(table.EntityType) is { } item:
                    Table(context, table, item, Rows(context, item, row), section);
                    break;
                case PdfForEachElement each when context.Data.Report.FindItem(each.EntityType) is { } item:
                    var first = true;
                    foreach (var child in Rows(context, item, row))
                    {
                        if (!first && each.NewPagePerRow) section.AddPageBreak();
                        first = false;
                        Elements(context, each.Body, item, child, section);
                    }
                    break;
                case PdfImageElement image when level is not null && row is not null && ReportData.Resolve(level, image.Field) is { } column:
                    if (row.ValueOf(column) is Guid id && context.Data.Media(id) is { } bytes)
                    {
                        var picture = section.AddImage("base64:" + Convert.ToBase64String(bytes));
                        picture.Width = Unit.FromMillimeter(image.WidthMm);
                        picture.LockAspectRatio = true;
                    }
                    break;
                case PdfSpacerElement spacer:
                    var space = section.AddParagraph();
                    space.Format.SpaceAfter = Unit.FromMillimeter(spacer.Millimetres);
                    space.Format.Font.Size = 1;
                    break;
                case PdfLineElement:
                    var line = section.AddParagraph();
                    line.Format.Borders.Bottom.Width = Unit.FromPoint(0.5);
                    line.Format.Borders.Bottom.Color = Rule;
                    line.Format.SpaceAfter = Unit.FromPoint(4);
                    line.Format.Font.Size = 2;
                    break;
                case PdfPageBreakElement:
                    section.AddPageBreak();
                    break;
            }
        }
    }

    /// <summary>Las filas de un nivel: las de primer orden en el cuerpo, las hijas de la fila en curso dentro de una sección.</summary>
    private static IReadOnlyList<ReportRow> Rows(Context context, ReportItemMetadata item, ReportRow? row)
        => row is null ? context.Data.RowsOf(item) : row.ChildrenOf(item);

    /// <summary>Pares «caption: valor» en dos columnas de pares.</summary>
    private static void Fields(Context context, PdfFieldsElement element, ReportItemMetadata level, ReportRow row, Section section)
    {
        var pairs = element.Fields.Select(f => ReportData.Resolve(level, f)).OfType<ReportColumnMetadata>()
            .Select(c => (Caption: c.Caption, Value: ReportValues.Text(c, row.ValueOf(c)))).ToList();
        if (pairs.Count == 0) return;
        var table = section.AddTable();
        table.Borders.Visible = false;
        var half = context.AvailableMm / 2;
        foreach (var width in new[] { half * 0.4, half * 0.6, half * 0.4, half * 0.6 })
            table.AddColumn(Unit.FromMillimeter(width));
        for (var i = 0; i < pairs.Count; i += 2)
        {
            var line = table.AddRow();
            for (var j = 0; j < 2 && i + j < pairs.Count; j++)
            {
                var caption = line.Cells[j * 2].AddParagraph(pairs[i + j].Caption);
                caption.Style = "Cell";
                caption.Format.Font.Color = Muted;
                line.Cells[j * 2 + 1].AddParagraph(pairs[i + j].Value).Style = "Cell";
            }
        }
        section.AddParagraph().Format.SpaceAfter = Unit.FromPoint(2);
    }

    private static void Table(Context context, PdfTableElement element, ReportItemMetadata item, IReadOnlyList<ReportRow> rows, Section section)
    {
        var columns = (element.Columns.Count > 0
                ? element.Columns.Select(c => (Layout: c, Column: item.FindColumn(c.Column)))
                : item.Columns.Take(DefaultMaxColumns).Select(c => (Layout: new PdfColumnLayout(Ref(c), null, null, false, null), Column: (ReportColumnMetadata?)c)))
            .Where(c => c.Column is not null).Select(c => (c.Layout, Column: c.Column!)).ToList();
        if (columns.Count == 0) return;

        var table = section.AddTable();
        table.Borders.Width = 0;
        table.Rows.LeftIndent = 0;
        var fixedWidth = columns.Sum(c => c.Layout.WidthMm ?? 0);
        var free = columns.Count(c => c.Layout.WidthMm is null);
        var share = free == 0 ? 0 : Math.Max(12, (context.AvailableMm - fixedWidth) / free);
        // La alineación va en cada párrafo: el estilo «Cell» de un párrafo pesa más que el formato de su columna.
        var aligns = columns.Select(c => Alignment(ReportValues.Align(c.Column, c.Layout.Align))).ToArray();
        foreach (var (layout, _) in columns)
            table.AddColumn(Unit.FromMillimeter(layout.WidthMm ?? share));

        var header = table.AddRow();
        header.HeadingFormat = true;
        header.Shading.Color = HeaderFill;
        header.Borders.Bottom.Width = Unit.FromPoint(0.75);
        header.Borders.Bottom.Color = Rule;
        for (var i = 0; i < columns.Count; i++)
        {
            var caption = header.Cells[i].AddParagraph(ReportValues.Caption(columns[i].Column, columns[i].Layout.CaptionKey));
            caption.Style = "Cell";
            caption.Format.Font.Bold = true;
            caption.Format.Alignment = aligns[i];
        }

        var totals = columns.Select(c => c.Layout.Total).ToArray();
        var hasTotals = element.Totals && totals.Any(t => t);
        var grand = new decimal[columns.Count];
        var group = new decimal[columns.Count];
        var groupColumn = element.GroupBy is { } groupBy ? item.FindColumn(groupBy) : null;
        string? currentGroup = null;
        var groupRows = 0;

        void Sums(Row target, decimal[] sums, string label)
        {
            target.Format.Font.Bold = true;
            target.Borders.Top.Width = Unit.FromPoint(0.5);
            target.Borders.Top.Color = Rule;
            var labelled = false;
            for (var i = 0; i < columns.Count; i++)
            {
                if (totals[i])
                {
                    var sum = target.Cells[i].AddParagraph(ReportValues.Text(columns[i].Column, ConvertBack(sums[i], columns[i].Column.ValueType)));
                    sum.Style = "Cell";
                    sum.Format.Alignment = aligns[i];
                }
                else if (!labelled)
                {
                    // La etiqueta ocupa las columnas sin total que la siguen, para que «Total Negotiation» no se parta.
                    var span = 0;
                    while (i + span + 1 < columns.Count && !totals[i + span + 1]) span++;
                    target.Cells[i].MergeRight = span;
                    var text = target.Cells[i].AddParagraph(label);
                    text.Style = "Cell";
                    text.Format.Alignment = ParagraphAlignment.Left;
                    labelled = true;
                }
                target.Cells[i].Format.Font.Bold = true;
            }
        }

        void CloseGroup()
        {
            if (groupColumn is null || currentGroup is null || !hasTotals || groupRows == 0) return;
            Sums(table.AddRow(), group, T("Total {0}", currentGroup));
            Array.Clear(group);
        }

        foreach (var row in rows)
        {
            if (groupColumn is not null)
            {
                var value = ReportValues.Text(groupColumn, row.Value(groupColumn));
                if (value != currentGroup)
                {
                    CloseGroup();
                    currentGroup = value;
                    groupRows = 0;
                    var heading = table.AddRow();
                    heading.Shading.Color = GroupFill;
                    heading.Cells[0].MergeRight = columns.Count - 1;
                    var text = heading.Cells[0].AddParagraph($"{groupColumn.Caption}: {(value.Length == 0 ? "—" : value)}");
                    text.Style = "Cell";
                    text.Format.Font.Bold = true;
                    text.Format.Alignment = ParagraphAlignment.Left;
                }
                groupRows++;
            }
            var line = table.AddRow();
            line.Borders.Bottom.Width = Unit.FromPoint(0.25);
            line.Borders.Bottom.Color = Rule;
            for (var i = 0; i < columns.Count; i++)
            {
                var value = row.Value(columns[i].Column);
                var cell = line.Cells[i].AddParagraph(ReportValues.Text(columns[i].Column, value));
                cell.Style = "Cell";
                cell.Format.Alignment = aligns[i];
                if (totals[i] && ReportValues.Number(value) is { } number)
                {
                    grand[i] += number;
                    group[i] += number;
                }
            }
        }
        CloseGroup();
        if (hasTotals && rows.Count > 0)
            Sums(table.AddRow(), grand, T("Total"));
        if (rows.Count == 0)
        {
            var empty = table.AddRow();
            empty.Cells[0].MergeRight = columns.Count - 1;
            var text = empty.Cells[0].AddParagraph(T("No rows."));
            text.Style = "Cell";
            text.Format.Font.Color = Muted;
            text.Format.Alignment = ParagraphAlignment.Left;
        }
        section.AddParagraph().Format.SpaceAfter = Unit.FromPoint(2);
    }

    /// <summary>Un total en el tipo de su columna, para que salga con el mismo formato (un entero sin decimales).</summary>
    private static object ConvertBack(decimal value, Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        return t == typeof(int) ? (int)value : t == typeof(long) ? (long)value : t == typeof(double) ? (double)value : t == typeof(float) ? (float)value : t == typeof(short) ? (short)value : value;
    }

    private static ParagraphAlignment Alignment(ReportAlign align) => align switch
    {
        ReportAlign.Right => ParagraphAlignment.Right,
        ReportAlign.Center => ParagraphAlignment.Center,
        _ => ParagraphAlignment.Left,
    };
}

/// <summary>Los filtros aplicados en la petición (solo en el diseño por defecto).</summary>
internal sealed record PdfDefaultFiltersElement : PdfElement;
