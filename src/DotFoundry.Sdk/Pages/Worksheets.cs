using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

// Diarios (03/12/2026, punto 4.5 del repaso): una lista que siempre está en edición, con las líneas de un lote, líneas
// nuevas al final y acciones que reciben todas las líneas del lote (ActionContext.Batch). Qué hace «Post» lo escribe la
// extensión: el framework da el lote, las líneas y los totales.

/// <summary>
/// Página diario: las líneas de <typeparamref name="TLine"/> de un lote, editables celda a celda sin pulsar «Edit list», con
/// las líneas nuevas al final (se insertan al salir de ellas). El lote se elige arriba y va en la dirección como filtro de
/// su campo (<c>/time-journal?BatchName=DEFAULT</c>); las acciones reciben todas sus líneas en <c>ActionContext.Batch</c>.
/// Los totales son los de las columnas (<c>Column(…).Total()</c>).
/// <code>
/// public sealed class TimeJournal : WorksheetPage&lt;TimeJournalLine&gt;
/// {
///     protected override void Build(WorksheetBuilder&lt;TimeJournalLine&gt; sheet)
///     {
///         sheet.Batch&lt;TimeJournalBatch&gt;(l =&gt; l.BatchName, createDefault: "DEFAULT");
///         sheet.Column(l =&gt; l.Date);
///         sheet.Column(l =&gt; l.Hours).Total();
///         sheet.NewLine(l =&gt; l.Date = DateOnly.FromDateTime(DateTime.Today));
///     }
///
///     [PageAction("Post", Promoted = true)]
///     public async Task Post(ActionContext&lt;TimeJournalLine&gt; context) { foreach (var line in context.Batch) … }
/// }
/// </code>
/// </summary>
public abstract class WorksheetPage<TLine> : PageDefinition where TLine : TableEntity
{
    public override PageKind Kind => PageKind.Worksheet;
    public override Type EntityType => typeof(TLine);

    protected abstract void Build(WorksheetBuilder<TLine> sheet);

    public override PageLayout BuildLayout()
    {
        var builder = new WorksheetBuilder<TLine>();
        Build(builder);
        return builder.ToLayout();
    }
}

/// <summary>
/// El constructor de un diario: el de una lista (<c>Column</c>, <c>FilterField</c>, <c>OrderBy</c>, <c>View</c>,
/// <c>FactBox</c>, <c>Editable</c>…) más el lote, las líneas de cada usuario y los valores de una línea nueva.
/// </summary>
public sealed class WorksheetBuilder<TLine> : ListBuilder<TLine> where TLine : TableEntity
{
    private PropertyInfo? _batchField;
    private Type? _batchTable;
    private string? _createDefault;
    private PropertyInfo? _userField;
    private Action<object>? _newLine;

    internal WorksheetBuilder() { }

    /// <summary>
    /// El lote: <paramref name="field"/> es un campo de la clave de la línea con <c>[TableRelation(typeof(TBatch))]</c>, y
    /// <typeparamref name="TBatch"/> una tabla con clave de un solo campo (<c>DF0223</c>). Arriba del diario sale un selector
    /// con los lotes; el elegido filtra las líneas y rellena las nuevas. Con <paramref name="createDefault"/>, ese lote se crea
    /// al abrir el diario si la tabla de lotes está vacía.
    /// </summary>
    public WorksheetBuilder<TLine> Batch<TBatch>(Expression<Func<TLine, string>> field, string? createDefault = null) where TBatch : TableEntity
    {
        _batchField = ExpressionHelper.Property(field);
        _batchTable = typeof(TBatch);
        _createDefault = createDefault;
        return this;
    }

    /// <summary>
    /// Cada usuario ve y crea solo sus líneas: un filtro fijo <c>%me</c> sobre <paramref name="field"/>, un campo
    /// <c>[UserCode]</c> (<c>DF0224</c> si no), que las líneas nuevas llevan con el código de quien las crea.
    /// </summary>
    public WorksheetBuilder<TLine> PerUser(Expression<Func<TLine, string>> field)
    {
        _userField = ExpressionHelper.Property(field);
        return this;
    }

    /// <summary>Valores de una línea nueva, después de los del lote y antes de que el usuario escriba.</summary>
    public WorksheetBuilder<TLine> NewLine(Action<TLine> defaults)
    {
        _newLine = line => defaults((TLine)line);
        return this;
    }

    internal override PageLayout ToLayout() => base.ToLayout() with
    {
        Worksheet = new WorksheetLayout(_batchField, _batchTable, _createDefault, _userField, _newLine),
    };
}

/// <summary>Declaración de un diario: el campo y la tabla del lote, el lote por defecto, el campo del usuario y los valores de una línea nueva.</summary>
public sealed record WorksheetLayout(PropertyInfo? BatchField, Type? BatchTable, string? CreateDefault, PropertyInfo? UserField, Action<object>? NewLine);
