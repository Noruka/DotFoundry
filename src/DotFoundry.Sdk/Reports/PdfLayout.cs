using System.Linq.Expressions;
using DotFoundry.Tables;

namespace DotFoundry.Reports;

/// <summary>Tamaño de papel de un informe PDF.</summary>
public enum ReportPaperSize { A4, A3, Letter, Legal }

/// <summary>Orientación de las páginas de un informe PDF.</summary>
public enum ReportOrientation { Portrait, Landscape }

/// <summary>Estilo de un texto del diseño PDF; los tamaños y la fuente los pone el motor.</summary>
public enum PdfTextStyle { Title, Heading, Subheading, Normal, Small, Bold }

/// <summary>Alineación de una columna de tabla; por defecto, los números a la derecha y el resto a la izquierda.</summary>
public enum ReportAlign { Left, Center, Right }

/// <summary>
/// El diseño PDF de un informe, escrito en C# con un constructor (13/11/2026; Shiruka: nada de plantillas Word). Lo que se
/// declara aquí es independiente de la librería que pinta el PDF: el runtime lo traduce a MigraDoc. El cuerpo se escribe de
/// arriba abajo: títulos, textos, una tabla por nivel del dataset o una sección por fila (<see cref="ForEach{T}"/>).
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

    /// <summary>Papel y orientación (por defecto, A4 vertical).</summary>
    public PdfLayout<TOptions> Paper(ReportPaperSize size, ReportOrientation orientation = ReportOrientation.Portrait)
    {
        _paper = size;
        _orientation = orientation;
        return this;
    }

    /// <summary>Márgenes de la página en milímetros (por defecto, 15).</summary>
    public PdfLayout<TOptions> Margins(double millimetres) { _margin = millimetres; return this; }

    /// <summary>Lo que se repite arriba de cada página.</summary>
    public PdfLayout<TOptions> Header(Action<PdfBand<TOptions>> header) { header(new PdfBand<TOptions>(_header)); return this; }

    /// <summary>Lo que se repite abajo de cada página.</summary>
    public PdfLayout<TOptions> Footer(Action<PdfBand<TOptions>> footer) { footer(new PdfBand<TOptions>(_footer)); return this; }

    /// <summary>Un título grande con un texto fijo (se traduce como cualquier caption).</summary>
    public PdfLayout<TOptions> Title(string text) { _body.Title(text); return this; }

    /// <summary>Un párrafo con un texto fijo.</summary>
    public PdfLayout<TOptions> Text(string text, PdfTextStyle style = PdfTextStyle.Normal) { _body.Text(text, style); return this; }

    /// <summary>Un párrafo calculado con las opciones, la empresa o la fecha (<c>s =&gt; $"Desde {s.Options.From:d}"</c>).</summary>
    public PdfLayout<TOptions> Text(Func<ReportScope<TOptions>, string> text, PdfTextStyle style = PdfTextStyle.Normal)
    {
        _body.Add(new PdfTextElement(null, (scope, _) => text((ReportScope<TOptions>)scope), style));
        return this;
    }

    /// <summary>Una tabla con las filas de un nivel de primer orden del dataset.</summary>
    public PdfLayout<TOptions> Table<T>(Action<PdfTable<T>>? table = null) where T : TableEntity { _body.Table(table); return this; }

    /// <summary>Una sección por cada fila de un nivel de primer orden: su cabecera, sus campos y las tablas de sus hijos.</summary>
    public PdfLayout<TOptions> ForEach<T>(Action<PdfSection<TOptions, T>> section, bool newPagePerRow = false) where T : TableEntity
    {
        _body.ForEach(section, newPagePerRow);
        return this;
    }

    /// <summary>Espacio vertical en milímetros.</summary>
    public PdfLayout<TOptions> Spacer(double millimetres = 4) { _body.Add(new PdfSpacerElement(millimetres)); return this; }

    /// <summary>Una línea horizontal de lado a lado.</summary>
    public PdfLayout<TOptions> Line() { _body.Add(new PdfLineElement()); return this; }

    /// <summary>Salto de página.</summary>
    public PdfLayout<TOptions> PageBreak() { _body.Add(new PdfPageBreakElement()); return this; }

    /// <summary>
    /// El diseño por defecto: título del informe, filtros aplicados y una tabla por nivel (un nivel con hijos, una sección por
    /// fila con sus campos y la tabla de cada hijo). Es lo que sale si el informe no declara <c>Pdf</c>.
    /// </summary>
    public PdfLayout<TOptions> Default() { _default = true; return this; }

    internal PdfDocumentLayout ToLayout() => new(_paper, _orientation, _margin, _header, _footer, _body.Elements, _default);
}

/// <summary>Cabecera o pie de página: textos cortos y el número de página.</summary>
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

    /// <summary>«Página N de M».</summary>
    public PdfBand<TOptions> PageNumbers() { _elements.Add(new PdfPageNumberElement()); return this; }

    public PdfBand<TOptions> Line() { _elements.Add(new PdfLineElement()); return this; }
}

/// <summary>Lo común del cuerpo del documento y de una sección: textos, tablas y secciones de un nivel.</summary>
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

/// <summary>Lo que se pinta por cada fila de un nivel (<see cref="PdfLayout{TOptions}.ForEach{T}"/>).</summary>
public sealed class PdfSection<TOptions, T> where TOptions : class where T : TableEntity
{
    internal PdfBody<TOptions, T> Body { get; } = new();

    internal PdfSection() { }

    /// <summary>Un encabezado con datos de la fila (<c>c =&gt; $"{c.No} · {c.Name}"</c>).</summary>
    public PdfSection<TOptions, T> Heading(Func<T, string> text) => Text(text, PdfTextStyle.Heading);

    /// <summary>Un párrafo con datos de la fila.</summary>
    public PdfSection<TOptions, T> Text(Func<T, string> text, PdfTextStyle style = PdfTextStyle.Normal)
    {
        Body.Add(new PdfTextElement(null, (_, row) => text((T)row!), style));
        return this;
    }

    /// <summary>Un párrafo con datos de la fila y del ámbito (opciones, padres, empresa).</summary>
    public PdfSection<TOptions, T> Text(Func<ReportScope<TOptions>, T, string> text, PdfTextStyle style = PdfTextStyle.Normal)
    {
        Body.Add(new PdfTextElement(null, (scope, row) => text((ReportScope<TOptions>)scope, (T)row!), style));
        return this;
    }

    /// <summary>Un párrafo con un texto fijo.</summary>
    public PdfSection<TOptions, T> Text(string text, PdfTextStyle style = PdfTextStyle.Normal) { Body.Text(text, style); return this; }

    /// <summary>Campos de la fila como pares «caption: valor», en dos columnas.</summary>
    public PdfSection<TOptions, T> Fields(params Expression<Func<T, object?>>[] fields)
    {
        Body.Add(new PdfFieldsElement(typeof(T), [.. fields.Select(f => ReportColumnRef.Of(typeof(T), f))]));
        return this;
    }

    /// <summary>Columnas calculadas de la fila (por su nombre) como pares «caption: valor».</summary>
    public PdfSection<TOptions, T> Fields(params string[] computed)
    {
        Body.Add(new PdfFieldsElement(typeof(T), [.. computed.Select(c => ReportColumnRef.Named(typeof(T), c))]));
        return this;
    }

    /// <summary>La imagen de un campo <c>[Media]</c> de la fila (un logotipo, una foto), con el ancho en milímetros.</summary>
    public PdfSection<TOptions, T> Image(Expression<Func<T, Guid?>> field, double widthMillimetres = 40)
    {
        Body.Add(new PdfImageElement(ReportColumnRef.Of(typeof(T), field), widthMillimetres));
        return this;
    }

    /// <summary>Una tabla con las filas de un nivel hijo de este.</summary>
    public PdfSection<TOptions, T> Table<TChild>(Action<PdfTable<TChild>>? table = null) where TChild : TableEntity { Body.Table(table); return this; }

    /// <summary>Una sección por cada fila de un nivel hijo de este.</summary>
    public PdfSection<TOptions, T> ForEach<TChild>(Action<PdfSection<TOptions, TChild>> section, bool newPagePerRow = false) where TChild : TableEntity
    {
        Body.ForEach(section, newPagePerRow);
        return this;
    }

    public PdfSection<TOptions, T> Spacer(double millimetres = 4) { Body.Add(new PdfSpacerElement(millimetres)); return this; }

    public PdfSection<TOptions, T> Line() { Body.Add(new PdfLineElement()); return this; }

    public PdfSection<TOptions, T> PageBreak() { Body.Add(new PdfPageBreakElement()); return this; }
}

/// <summary>Una tabla con las filas de un nivel: sus columnas, totales y agrupación.</summary>
public sealed class PdfTable<T> where T : TableEntity
{
    private readonly List<PdfColumnLayout> _columns = [];
    private ReportColumnRef? _groupBy;
    private bool _totals = true;

    internal PdfTable() { }

    /// <summary>
    /// Una columna con un campo de la fila. <paramref name="total"/> la suma al pie de la tabla (y de cada grupo); el ancho
    /// es en milímetros (sin él, se reparte el sitio que queda).
    /// </summary>
    public PdfTable<T> Column(Expression<Func<T, object?>> field, string? caption = null, double? width = null, bool total = false, ReportAlign? align = null)
    {
        _columns.Add(new PdfColumnLayout(ReportColumnRef.Of(typeof(T), field), caption, width, total, align));
        return this;
    }

    /// <summary>Una columna calculada del nivel, por su nombre.</summary>
    public PdfTable<T> Column(string computed, string? caption = null, double? width = null, bool total = false, ReportAlign? align = null)
    {
        _columns.Add(new PdfColumnLayout(ReportColumnRef.Named(typeof(T), computed), caption, width, total, align));
        return this;
    }

    /// <summary>Agrupa las filas por un campo (deben venir ordenadas por él): una fila de cabecera por grupo y su subtotal.</summary>
    public PdfTable<T> GroupBy(Expression<Func<T, object?>> field) { _groupBy = ReportColumnRef.Of(typeof(T), field); return this; }

    /// <summary>Sin fila de totales al pie (por defecto la hay si alguna columna lleva <c>total</c>).</summary>
    public PdfTable<T> WithoutTotals() { _totals = false; return this; }

    internal PdfTableElement ToLayout() => new(typeof(T), _columns, _groupBy, _totals);
}

/// <summary>Un elemento del diseño PDF.</summary>
public abstract record PdfElement;

/// <summary>Un texto fijo (<see cref="Literal"/>, que se traduce) o calculado con el ámbito y la fila actual.</summary>
public sealed record PdfTextElement(string? Literal, Func<ReportScope, TableEntity?, string?>? Dynamic, PdfTextStyle Style) : PdfElement;

/// <summary>Campos de la fila actual de un nivel como pares «caption: valor».</summary>
public sealed record PdfFieldsElement(Type EntityType, IReadOnlyList<ReportColumnRef> Fields) : PdfElement;

/// <summary>Una tabla con las filas de un nivel; sin columnas, las del nivel.</summary>
public sealed record PdfTableElement(Type EntityType, IReadOnlyList<PdfColumnLayout> Columns, ReportColumnRef? GroupBy, bool Totals) : PdfElement;

/// <summary>Una columna de una tabla del PDF.</summary>
public sealed record PdfColumnLayout(ReportColumnRef Column, string? CaptionKey, double? WidthMm, bool Total, ReportAlign? Align);

/// <summary>Una sección por cada fila de un nivel.</summary>
public sealed record PdfForEachElement(Type EntityType, IReadOnlyList<PdfElement> Body, bool NewPagePerRow) : PdfElement;

/// <summary>La imagen de un campo <c>[Media]</c>.</summary>
public sealed record PdfImageElement(ReportColumnRef Field, double WidthMm) : PdfElement;

public sealed record PdfSpacerElement(double Millimetres) : PdfElement;

public sealed record PdfLineElement : PdfElement;

public sealed record PdfPageBreakElement : PdfElement;

/// <summary>«Página N de M» (en la cabecera o el pie).</summary>
public sealed record PdfPageNumberElement : PdfElement;

/// <summary>El diseño PDF declarado. <see cref="IsDefault"/>: el motor genera el diseño por defecto a partir del dataset.</summary>
public sealed record PdfDocumentLayout(
    ReportPaperSize Paper,
    ReportOrientation Orientation,
    double MarginMm,
    IReadOnlyList<PdfElement> Header,
    IReadOnlyList<PdfElement> Footer,
    IReadOnlyList<PdfElement> Body,
    bool IsDefault);
