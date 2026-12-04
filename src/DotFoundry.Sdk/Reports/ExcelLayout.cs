using System.Linq.Expressions;
using DotFoundry.Tables;

namespace DotFoundry.Reports;

/// <summary>
/// A report's Excel layout: one sheet per dataset data item to export, with real types in each cell (date, number,
/// boolean), a header row, autofilter and the first row frozen. The runtime renders it with ClosedXML.
/// </summary>
public sealed class ExcelLayout<TOptions> where TOptions : class
{
    private readonly List<ExcelSheetLayout> _sheets = [];
    private bool _default;

    internal ExcelLayout() { }

    /// <summary>
    /// A sheet with the rows of the data item of table <typeparamref name="T"/> (at any depth of the dataset). Without
    /// configuration, with the data item's columns.
    /// </summary>
    public ExcelLayout<TOptions> Sheet<T>(string name, Action<ExcelSheet<T>>? sheet = null) where T : TableEntity
    {
        var builder = new ExcelSheet<T>();
        sheet?.Invoke(builder);
        _sheets.Add(builder.ToLayout(name));
        return this;
    }

    /// <summary>One sheet per dataset data item, with its columns and its parents' key columns. Used when <c>Excel</c> is not declared.</summary>
    public ExcelLayout<TOptions> Default() { _default = true; return this; }

    internal ExcelWorkbookLayout ToLayout() => new(_sheets, _default);
}

/// <summary>The columns of a sheet.</summary>
public sealed class ExcelSheet<T> where T : TableEntity
{
    private readonly List<ExcelColumnLayout> _columns = [];
    private bool _totals;

    internal ExcelSheet() { }

    /// <summary>A column with a field of the row.</summary>
    public ExcelSheet<T> Column(Expression<Func<T, object?>> field, string? caption = null)
    {
        _columns.Add(new ExcelColumnLayout(ReportColumnRef.Of(typeof(T), field), caption));
        return this;
    }

    /// <summary>A computed column of the data item, by name.</summary>
    public ExcelSheet<T> Column(string computed, string? caption = null)
    {
        _columns.Add(new ExcelColumnLayout(ReportColumnRef.Named(typeof(T), computed), caption));
        return this;
    }

    /// <summary>
    /// Columns of a parent data item repeated on each row (the customer on each entry), before the item's own columns, so
    /// the sheet can be filtered and grouped without looking up the parent.
    /// </summary>
    public ExcelSheet<T> WithParent<TParent>(params Expression<Func<TParent, object?>>[] fields) where TParent : TableEntity
    {
        _columns.InsertRange(_columns.Count(c => c.Column.EntityType != typeof(T)),
            fields.Select(f => new ExcelColumnLayout(ReportColumnRef.Of(typeof(TParent), f), null)));
        return this;
    }

    /// <summary>A totals row at the end with the sum of the numeric columns (<c>SUBTOTAL</c> formulas, which respect the autofilter).</summary>
    public ExcelSheet<T> Totals(bool totals = true) { _totals = totals; return this; }

    internal ExcelSheetLayout ToLayout(string name) => new(name, typeof(T), _columns, _totals);
}

/// <summary>The declared Excel layout. <see cref="IsDefault"/>: one sheet per data item.</summary>
public sealed record ExcelWorkbookLayout(IReadOnlyList<ExcelSheetLayout> Sheets, bool IsDefault);

/// <summary>A sheet: its name, the data item whose rows it holds and its columns (empty: the data item's).</summary>
public sealed record ExcelSheetLayout(string Name, Type EntityType, IReadOnlyList<ExcelColumnLayout> Columns, bool Totals);

/// <summary>A column of a sheet: a field or a computed column, of the data item or of a parent.</summary>
public sealed record ExcelColumnLayout(ReportColumnRef Column, string? CaptionKey);
