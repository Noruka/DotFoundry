using System.Linq.Expressions;
using DotFoundry.Tables;

namespace DotFoundry.Reports;

/// <summary>Paper size of a PDF report.</summary>
public enum ReportPaperSize { A4, A3, Letter, Legal }

/// <summary>Page orientation of a PDF report.</summary>
public enum ReportOrientation { Portrait, Landscape }

/// <summary>Style of a text in the PDF layout; sizes and font are set by the engine.</summary>
public enum PdfTextStyle { Title, Heading, Subheading, Normal, Small, Bold }

/// <summary>Alignment of a table column; by default, numbers to the right and everything else to the left.</summary>
public enum ReportAlign { Left, Center, Right }

/// <summary>
/// A report's PDF layout, written in C# with a builder. What is declared here is independent of the library that renders
/// the PDF: the runtime translates it to MigraDoc. The body is written top to bottom: titles, texts, a table per dataset
/// data item or a section per row (<see cref="ForEach{T}"/>).
/// </summary>
public sealed class PdfLayout<TOptions> where TOptions : class
{
    private readonly List<PdfElement> _header = [];
    private readonly List<PdfElement> _footer = [];
    private readonly PdfBody<TOptions, TableEntity> _body = new();
    private ReportPaperSize _paper = ReportPaperSize.A4;
    private ReportOrientation _orientation = ReportOrientation.Portrait;
    private double _margin = 15;
    private bool _default;

    internal PdfLayout() { }

    /// <summary>Paper and orientation (A4 portrait by default).</summary>
    public PdfLayout<TOptions> Paper(ReportPaperSize size, ReportOrientation orientation = ReportOrientation.Portrait)
    {
        _paper = size;
        _orientation = orientation;
        return this;
    }

    /// <summary>Page margins in millimetres (15 by default).</summary>
    public PdfLayout<TOptions> Margins(double millimetres) { _margin = millimetres; return this; }

    /// <summary>What repeats at the top of each page.</summary>
    public PdfLayout<TOptions> Header(Action<PdfBand<TOptions>> header) { header(new PdfBand<TOptions>(_header)); return this; }

    /// <summary>What repeats at the bottom of each page.</summary>
    public PdfLayout<TOptions> Footer(Action<PdfBand<TOptions>> footer) { footer(new PdfBand<TOptions>(_footer)); return this; }

    /// <summary>A large title with fixed text (translated like any caption).</summary>
    public PdfLayout<TOptions> Title(string text) { _body.Title(text); return this; }

    /// <summary>A paragraph with fixed text.</summary>
    public PdfLayout<TOptions> Text(string text, PdfTextStyle style = PdfTextStyle.Normal) { _body.Text(text, style); return this; }

    /// <summary>A paragraph computed from the options, the company or the date (<c>s =&gt; $"From {s.Options.From:d}"</c>).</summary>
    public PdfLayout<TOptions> Text(Func<ReportScope<TOptions>, string> text, PdfTextStyle style = PdfTextStyle.Normal)
    {
        _body.Add(new PdfTextElement(null, (scope, _) => text((ReportScope<TOptions>)scope), style));
        return this;
    }

    /// <summary>A table with the rows of a top-level dataset data item.</summary>
    public PdfLayout<TOptions> Table<T>(Action<PdfTable<T>>? table = null) where T : TableEntity { _body.Table(table); return this; }

    /// <summary>A section for each row of a top-level data item: its header, its fields and its children's tables.</summary>
    public PdfLayout<TOptions> ForEach<T>(Action<PdfSection<TOptions, T>> section, bool newPagePerRow = false) where T : TableEntity
    {
        _body.ForEach(section, newPagePerRow);
        return this;
    }

    /// <summary>Vertical space in millimetres.</summary>
    public PdfLayout<TOptions> Spacer(double millimetres = 4) { _body.Add(new PdfSpacerElement(millimetres)); return this; }

    /// <summary>A horizontal line from edge to edge.</summary>
    public PdfLayout<TOptions> Line() { _body.Add(new PdfLineElement()); return this; }

    /// <summary>Page break.</summary>
    public PdfLayout<TOptions> PageBreak() { _body.Add(new PdfPageBreakElement()); return this; }

    /// <summary>
    /// The default layout: report title, applied filters and one table per data item (a data item with children gets a
    /// section per row with its fields and each child's table). Used when the report does not declare <c>Pdf</c>.
    /// </summary>
    public PdfLayout<TOptions> Default() { _default = true; return this; }

    internal PdfDocumentLayout ToLayout() => new(_paper, _orientation, _margin, _header, _footer, _body.Elements, _default);
}

/// <summary>Page header or footer: short texts and the page number.</summary>
public sealed class PdfBand<TOptions> where TOptions : class
{
    private readonly List<PdfElement> _elements;

    internal PdfBand(List<PdfElement> elements) => _elements = elements;

    public PdfBand<TOptions> Title(string text) { _elements.Add(new PdfTextElement(text, null, PdfTextStyle.Title)); return this; }

    public PdfBand<TOptions> Text(string text, PdfTextStyle style = PdfTextStyle.Small) { _elements.Add(new PdfTextElement(text, null, style)); return this; }

    public PdfBand<TOptions> Text(Func<ReportScope<TOptions>, string> text, PdfTextStyle style = PdfTextStyle.Small)
    {
        _elements.Add(new PdfTextElement(null, (scope, _) => text((ReportScope<TOptions>)scope), style));
        return this;
    }

    /// <summary>"Page N of M".</summary>
    public PdfBand<TOptions> PageNumbers() { _elements.Add(new PdfPageNumberElement()); return this; }

    public PdfBand<TOptions> Line() { _elements.Add(new PdfLineElement()); return this; }
}

/// <summary>Common to the document body and a section: texts, tables and per-row sections of a data item.</summary>
internal sealed class PdfBody<TOptions, TRow> where TOptions : class
{
    public List<PdfElement> Elements { get; } = [];

    public void Add(PdfElement element) => Elements.Add(element);

    public void Title(string text) => Elements.Add(new PdfTextElement(text, null, PdfTextStyle.Title));

    public void Text(string text, PdfTextStyle style) => Elements.Add(new PdfTextElement(text, null, style));

    public void Table<T>(Action<PdfTable<T>>? configure) where T : TableEntity
    {
        var table = new PdfTable<T>();
        configure?.Invoke(table);
        Elements.Add(table.ToLayout());
    }

    public void ForEach<T>(Action<PdfSection<TOptions, T>> configure, bool newPage) where T : TableEntity
    {
        var section = new PdfSection<TOptions, T>();
        configure(section);
        Elements.Add(new PdfForEachElement(typeof(T), section.Body.Elements, newPage));
    }
}

/// <summary>What is rendered for each row of a data item (<see cref="PdfLayout{TOptions}.ForEach{T}"/>).</summary>
public sealed class PdfSection<TOptions, T> where TOptions : class where T : TableEntity
{
    internal PdfBody<TOptions, T> Body { get; } = new();

    internal PdfSection() { }

    /// <summary>A heading with data from the row (<c>c =&gt; $"{c.No} · {c.Name}"</c>).</summary>
    public PdfSection<TOptions, T> Heading(Func<T, string> text) => Text(text, PdfTextStyle.Heading);

    /// <summary>A paragraph with data from the row.</summary>
    public PdfSection<TOptions, T> Text(Func<T, string> text, PdfTextStyle style = PdfTextStyle.Normal)
    {
        Body.Add(new PdfTextElement(null, (_, row) => text((T)row!), style));
        return this;
    }

    /// <summary>A paragraph with data from the row and the scope (options, parents, company).</summary>
    public PdfSection<TOptions, T> Text(Func<ReportScope<TOptions>, T, string> text, PdfTextStyle style = PdfTextStyle.Normal)
    {
        Body.Add(new PdfTextElement(null, (scope, row) => text((ReportScope<TOptions>)scope, (T)row!), style));
        return this;
    }

    /// <summary>A paragraph with fixed text.</summary>
    public PdfSection<TOptions, T> Text(string text, PdfTextStyle style = PdfTextStyle.Normal) { Body.Text(text, style); return this; }

    /// <summary>Fields of the row as "caption: value" pairs, in two columns.</summary>
    public PdfSection<TOptions, T> Fields(params Expression<Func<T, object?>>[] fields)
    {
        Body.Add(new PdfFieldsElement(typeof(T), [.. fields.Select(f => ReportColumnRef.Of(typeof(T), f))]));
        return this;
    }

    /// <summary>Computed columns of the row (by name) as "caption: value" pairs.</summary>
    public PdfSection<TOptions, T> Fields(params string[] computed)
    {
        Body.Add(new PdfFieldsElement(typeof(T), [.. computed.Select(c => ReportColumnRef.Named(typeof(T), c))]));
        return this;
    }

    /// <summary>The image of a <c>[Media]</c> field of the row (a logo, a photo), with the width in millimetres.</summary>
    public PdfSection<TOptions, T> Image(Expression<Func<T, Guid?>> field, double widthMillimetres = 40)
    {
        Body.Add(new PdfImageElement(ReportColumnRef.Of(typeof(T), field), widthMillimetres));
        return this;
    }

    /// <summary>A table with the rows of a child data item of this one.</summary>
    public PdfSection<TOptions, T> Table<TChild>(Action<PdfTable<TChild>>? table = null) where TChild : TableEntity { Body.Table(table); return this; }

    /// <summary>A section for each row of a child data item of this one.</summary>
    public PdfSection<TOptions, T> ForEach<TChild>(Action<PdfSection<TOptions, TChild>> section, bool newPagePerRow = false) where TChild : TableEntity
    {
        Body.ForEach(section, newPagePerRow);
        return this;
    }

    public PdfSection<TOptions, T> Spacer(double millimetres = 4) { Body.Add(new PdfSpacerElement(millimetres)); return this; }

    public PdfSection<TOptions, T> Line() { Body.Add(new PdfLineElement()); return this; }

    public PdfSection<TOptions, T> PageBreak() { Body.Add(new PdfPageBreakElement()); return this; }
}

/// <summary>A table with the rows of a data item: its columns, totals and grouping.</summary>
public sealed class PdfTable<T> where T : TableEntity
{
    private readonly List<PdfColumnLayout> _columns = [];
    private ReportColumnRef? _groupBy;
    private bool _totals = true;

    internal PdfTable() { }

    /// <summary>
    /// A column with a field of the row. <paramref name="total"/> sums it at the foot of the table (and of each group);
    /// the width is in millimetres (without it, the remaining space is shared out).
    /// </summary>
    public PdfTable<T> Column(Expression<Func<T, object?>> field, string? caption = null, double? width = null, bool total = false, ReportAlign? align = null)
    {
        _columns.Add(new PdfColumnLayout(ReportColumnRef.Of(typeof(T), field), caption, width, total, align));
        return this;
    }

    /// <summary>A computed column of the data item, by name.</summary>
    public PdfTable<T> Column(string computed, string? caption = null, double? width = null, bool total = false, ReportAlign? align = null)
    {
        _columns.Add(new PdfColumnLayout(ReportColumnRef.Named(typeof(T), computed), caption, width, total, align));
        return this;
    }

    /// <summary>Groups the rows by a field (they must be sorted by it): a header row per group and its subtotal.</summary>
    public PdfTable<T> GroupBy(Expression<Func<T, object?>> field) { _groupBy = ReportColumnRef.Of(typeof(T), field); return this; }

    /// <summary>No totals row at the foot (by default there is one if any column has <c>total</c>).</summary>
    public PdfTable<T> WithoutTotals() { _totals = false; return this; }

    internal PdfTableElement ToLayout() => new(typeof(T), _columns, _groupBy, _totals);
}

/// <summary>An element of the PDF layout.</summary>
public abstract record PdfElement;

/// <summary>A fixed text (<see cref="Literal"/>, which is translated) or one computed from the scope and the current row.</summary>
public sealed record PdfTextElement(string? Literal, Func<ReportScope, TableEntity?, string?>? Dynamic, PdfTextStyle Style) : PdfElement;

/// <summary>Fields of a data item's current row as "caption: value" pairs.</summary>
public sealed record PdfFieldsElement(Type EntityType, IReadOnlyList<ReportColumnRef> Fields) : PdfElement;

/// <summary>A table with the rows of a data item; without columns, the data item's.</summary>
public sealed record PdfTableElement(Type EntityType, IReadOnlyList<PdfColumnLayout> Columns, ReportColumnRef? GroupBy, bool Totals) : PdfElement;

/// <summary>A column of a PDF table.</summary>
public sealed record PdfColumnLayout(ReportColumnRef Column, string? CaptionKey, double? WidthMm, bool Total, ReportAlign? Align);

/// <summary>A section for each row of a data item.</summary>
public sealed record PdfForEachElement(Type EntityType, IReadOnlyList<PdfElement> Body, bool NewPagePerRow) : PdfElement;

/// <summary>The image of a <c>[Media]</c> field.</summary>
public sealed record PdfImageElement(ReportColumnRef Field, double WidthMm) : PdfElement;

public sealed record PdfSpacerElement(double Millimetres) : PdfElement;

public sealed record PdfLineElement : PdfElement;

public sealed record PdfPageBreakElement : PdfElement;

/// <summary>"Page N of M" (in the header or footer).</summary>
public sealed record PdfPageNumberElement : PdfElement;

/// <summary>The declared PDF layout. <see cref="IsDefault"/>: the engine generates the default layout from the dataset.</summary>
public sealed record PdfDocumentLayout(
    ReportPaperSize Paper,
    ReportOrientation Orientation,
    double MarginMm,
    IReadOnlyList<PdfElement> Header,
    IReadOnlyList<PdfElement> Footer,
    IReadOnlyList<PdfElement> Body,
    bool IsDefault);
