using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

// A worksheet is a list that is always in edit mode, showing the lines of one batch, with new lines at the end and
// actions that receive all the batch's lines (ActionContext.Batch). What "Post" does is up to the extension: the
// framework provides the batch, the lines and the totals.

/// <summary>
/// Worksheet page: the <typeparamref name="TLine"/> lines of a batch, editable cell by cell without clicking "Edit list",
/// with new lines at the end (inserted when leaving them). The batch is picked at the top and goes in the address as a
/// filter on its field (<c>/time-journal?BatchName=DEFAULT</c>); actions receive all its lines in
/// <c>ActionContext.Batch</c>. Totals are the columns' (<c>Column(…).Total()</c>).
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
/// A worksheet's builder: a list's (<c>Column</c>, <c>FilterField</c>, <c>OrderBy</c>, <c>View</c>, <c>FactBox</c>,
/// <c>Editable</c>…) plus the batch, per-user lines and the values of a new line.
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
    /// The batch: <paramref name="field"/> is a field of the line's key with <c>[TableRelation(typeof(TBatch))]</c>, and
    /// <typeparamref name="TBatch"/> a table with a single-field key (<c>DF0223</c>). A selector with the batches appears
    /// at the top of the worksheet; the selected one filters the lines and fills new ones. With
    /// <paramref name="createDefault"/>, that batch is created when the worksheet opens if the batch table is empty.
    /// </summary>
    public WorksheetBuilder<TLine> Batch<TBatch>(Expression<Func<TLine, string>> field, string? createDefault = null) where TBatch : TableEntity
    {
        _batchField = ExpressionHelper.Property(field);
        _batchTable = typeof(TBatch);
        _createDefault = createDefault;
        return this;
    }

    /// <summary>
    /// Each user sees and creates only their own lines: a fixed <c>%me</c> filter on <paramref name="field"/>, a
    /// <c>[UserCode]</c> field (<c>DF0224</c> otherwise), which new lines get with the creator's code.
    /// </summary>
    public WorksheetBuilder<TLine> PerUser(Expression<Func<TLine, string>> field)
    {
        _userField = ExpressionHelper.Property(field);
        return this;
    }

    /// <summary>Values of a new line, after the batch's and before the user types.</summary>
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

/// <summary>Declaration of a worksheet: the batch field and table, the default batch, the user field and the values of a new line.</summary>
public sealed record WorksheetLayout(PropertyInfo? BatchField, Type? BatchTable, string? CreateDefault, PropertyInfo? UserField, Action<object>? NewLine);
