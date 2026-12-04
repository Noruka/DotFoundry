using System.Linq.Expressions;
using DotFoundry.Tables;

namespace DotFoundry.Reports;

/// <summary>
/// El diseño Excel de un informe (13/11/2026): una hoja por nivel del dataset que se quiera sacar, con tipos reales en cada
/// celda (fecha, número, booleano), cabecera, autofiltro y la primera fila fija. Lo pinta el runtime con ClosedXML.
/// </summary>
public sealed class ExcelLayout<TOptions> where TOptions : class
{
    private readonly List<ExcelSheetLayout> _sheets = [];
    private bool _default;

    internal ExcelLayout() { }

    /// <summary>
    /// Una hoja con las filas del nivel de la tabla <typeparamref name="T"/> (de cualquier profundidad del dataset). Sin
    /// configurar, con las columnas del nivel.
    /// </summary>
    public ExcelLayout<TOptions> Sheet<T>(string name, Action<ExcelSheet<T>>? sheet = null) where T : TableEntity
    {
        var builder = new ExcelSheet<T>();
        sheet?.Invoke(builder);
        _sheets.Add(builder.ToLayout(name));
        return this;
    }

    /// <summary>Una hoja por nivel del dataset, con sus columnas y las de la clave de sus padres. Es lo que sale sin declarar <c>Excel</c>.</summary>
    public ExcelLayout<TOptions> Default() { _default = true; return this; }

    internal ExcelWorkbookLayout ToLayout() => new(_sheets, _default);
}

/// <summary>Las columnas de una hoja.</summary>
public sealed class ExcelSheet<T> where T : TableEntity
{
    private readonly List<ExcelColumnLayout> _columns = [];
    private bool _totals;

    internal ExcelSheet() { }

    /// <summary>Una columna con un campo de la fila.</summary>
    public ExcelSheet<T> Column(Expression<Func<T, object?>> field, string? caption = null)
    {
        _columns.Add(new ExcelColumnLayout(ReportColumnRef.Of(typeof(T), field), caption));
        return this;
    }

    /// <summary>Una columna calculada del nivel, por su nombre.</summary>
    public ExcelSheet<T> Column(string computed, string? caption = null)
    {
        _columns.Add(new ExcelColumnLayout(ReportColumnRef.Named(typeof(T), computed), caption));
        return this;
    }

    /// <summary>
    /// Columnas de un nivel padre repetidas en cada fila (el cliente en cada movimiento), delante de las propias: así la hoja
    /// se puede filtrar y agrupar sin buscar el padre.
    /// </summary>
    public ExcelSheet<T> WithParent<TParent>(params Expression<Func<TParent, object?>>[] fields) where TParent : TableEntity
    {
        _columns.InsertRange(_columns.Count(c => c.Column.EntityType != typeof(T)),
            fields.Select(f => new ExcelColumnLayout(ReportColumnRef.Of(typeof(TParent), f), null)));
        return this;
    }

    /// <summary>Una fila de totales al final con la suma de las columnas numéricas (fórmulas <c>SUBTOTAL</c>, que respetan el autofiltro).</summary>
    public ExcelSheet<T> Totals(bool totals = true) { _totals = totals; return this; }

    internal ExcelSheetLayout ToLayout(string name) => new(name, typeof(T), _columns, _totals);
}

/// <summary>El diseño Excel declarado. <see cref="IsDefault"/>: una hoja por nivel.</summary>
public sealed record ExcelWorkbookLayout(IReadOnlyList<ExcelSheetLayout> Sheets, bool IsDefault);

/// <summary>Una hoja: su nombre, el nivel cuyas filas lleva y sus columnas (vacías: las del nivel).</summary>
public sealed record ExcelSheetLayout(string Name, Type EntityType, IReadOnlyList<ExcelColumnLayout> Columns, bool Totals);

/// <summary>Una columna de una hoja: un campo o una columna calculada, del nivel o de un padre.</summary>
public sealed record ExcelColumnLayout(ReportColumnRef Column, string? CaptionKey);
