using System.Reflection;
using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Reports;

/// <summary>
/// Marks a class as a report. Its name is its identity in the environment and its address
/// (<c>/reports/customer-statement</c>): lowercase letters, digits, <c>-</c> and <c>_</c>, 1 to 50 characters, unique
/// across extensions (<c>DF0250</c>). With a usage category it appears in the search (Ctrl+K), like a page: a built-in
/// one or the extension's own (<see cref="UsageCategoryDefinition"/>, <c>[Report&lt;FleetCategory&gt;("vehicle-usage")]</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public class ReportAttribute : Attribute
{
    /// <summary>A report in a built-in search group, or out of the search with <see cref="UsageCategory.None"/>.</summary>
    public ReportAttribute(string name, UsageCategory category = UsageCategory.None)
    {
        Name = name;
        Category = category;
    }

    private protected ReportAttribute(string name, Type category)
    {
        Name = name;
        CategoryType = category;
    }

    public string Name { get; }

    /// <summary>The built-in search group; <see cref="UsageCategory.None"/> when the report uses <see cref="CategoryType"/>.</summary>
    public UsageCategory Category { get; }

    /// <summary>The extension's own search group (<see cref="UsageCategoryDefinition"/>), or null.</summary>
    public Type? CategoryType { get; }

    /// <summary>
    /// Always in the background: the result goes to the user's report inbox instead of downloading immediately.
    /// For slow reports (many rows, computations with queries). Without it, the user can choose it on the request page.
    /// </summary>
    public bool Background { get; set; }
}

/// <summary>A report in a search group declared by an extension: <typeparamref name="TCategory"/> derives from <see cref="UsageCategoryDefinition"/>.</summary>
public sealed class ReportAttribute<TCategory>(string name) : ReportAttribute(name, typeof(TCategory)) where TCategory : UsageCategoryDefinition;

/// <summary>The options of a report that asks for nothing: its request page only has the filters and the format.</summary>
public sealed class NoReportOptions;

/// <summary>
/// Common base of reports, used by the metadata compiler. A report derives from <see cref="ReportDefinition{TOptions}"/>
/// (with options) or from <see cref="ReportDefinition"/> (without).
/// </summary>
public abstract class ReportBase
{
    /// <summary>The options class: a virtual table without a source, or <see cref="NoReportOptions"/>.</summary>
    public abstract Type OptionsType { get; }

    /// <summary>Runs <c>Dataset</c>, <c>Pdf</c> and <c>Excel</c> and returns the declaration; called by the metadata compiler.</summary>
    public abstract ReportLayout BuildLayout();
}

/// <summary>
/// A report with options: <typeparamref name="TOptions"/> is a virtual table without a source
/// (<c>[Table("x", Type = TableType.Virtual)]</c>), like an action's options. It declares the dataset (which rows it
/// reads, <see cref="Dataset"/>) and, optionally, a PDF layout (<see cref="Pdf"/>) and an Excel layout
/// (<see cref="Excel"/>); without them a default one is generated with the dataset's columns.
/// </summary>
public abstract class ReportDefinition<TOptions> : ReportBase where TOptions : class
{
    public sealed override Type OptionsType => typeof(TOptions);

    /// <summary>Which rows the report reads: a tree of linked tables.</summary>
    protected abstract void Dataset(DatasetBuilder<TOptions> dataset);

    /// <summary>The PDF layout. If not declared, one table per dataset data item.</summary>
    protected virtual void Pdf(PdfLayout<TOptions> pdf) => pdf.Default();

    /// <summary>The Excel layout. If not declared, one sheet per dataset data item.</summary>
    protected virtual void Excel(ExcelLayout<TOptions> excel) => excel.Default();

    public sealed override ReportLayout BuildLayout()
    {
        var dataset = new DatasetBuilder<TOptions>();
        Dataset(dataset);
        var pdf = new PdfLayout<TOptions>();
        Pdf(pdf);
        var excel = new ExcelLayout<TOptions>();
        Excel(excel);
        return new ReportLayout(typeof(TOptions), dataset.ToLayout(), pdf.ToLayout(), excel.ToLayout());
    }
}

/// <summary>A report without options: the request page only has the dataset filters and the format.</summary>
public abstract class ReportDefinition : ReportDefinition<NoReportOptions>;

/// <summary>
/// What a report's code sees while it runs (async computed columns and layout texts): the options, the data of its unit
/// of work, who runs it and the row of each parent data item.
/// </summary>
public abstract class ReportScope
{
    private readonly Func<Type, TableEntity?> _parents;

    protected ReportScope(object options, IDataContext data, ICurrentUser user, string? companyName, DateTimeOffset now, Func<Type, TableEntity?> parents, CancellationToken cancellationToken)
    {
        OptionsObject = options;
        Data = data;
        User = user;
        CompanyName = companyName;
        Now = now;
        _parents = parents;
        CancellationToken = cancellationToken;
    }

    /// <summary>The untyped options; code uses <see cref="ReportScope{TOptions}.Options"/>.</summary>
    public object OptionsObject { get; }

    /// <summary>Queries inside the report's transaction (read-only: it is rolled back at the end).</summary>
    public IDataContext Data { get; }

    public ICurrentUser User { get; }

    /// <summary>The company the report runs in.</summary>
    public string? CompanyName { get; }

    /// <summary>The moment the report started (the same for all rows).</summary>
    public DateTimeOffset Now { get; }

    public CancellationToken CancellationToken { get; }

    /// <summary>The current row of the parent data item of table <typeparamref name="TParent"/>, or null if there is none (or it is not a parent).</summary>
    public TParent? Parent<TParent>() where TParent : TableEntity => (TParent?)_parents(typeof(TParent));
}

/// <summary>A report's scope with its typed options.</summary>
public sealed class ReportScope<TOptions>(TOptions options, IDataContext data, ICurrentUser user, string? companyName, DateTimeOffset now, Func<Type, TableEntity?> parents, CancellationToken cancellationToken)
    : ReportScope(options, data, user, companyName, now, parents, cancellationToken) where TOptions : class
{
    public TOptions Options { get; } = options;
}

/// <summary>Immutable result of <c>BuildLayout</c>: what the compiler validates and the report engine runs.</summary>
public sealed record ReportLayout(Type OptionsType, IReadOnlyList<DataItemLayout> Items, PdfDocumentLayout Pdf, ExcelWorkbookLayout Excel);

/// <summary>Output format of a report.</summary>
public enum ReportFormat
{
    Pdf,
    Excel,
}

/// <summary>A generated report: the file and how many rows it read.</summary>
public sealed record ReportOutput(string FileName, string ContentType, byte[] Content, int Rows)
{
    /// <summary>As an action file, to deliver it with <see cref="ActionContext.Download"/>.</summary>
    public ActionFile ToFile() => new(FileName, ContentType, Content);
}

/// <summary>
/// Generates reports from code: an action resolves it through dependency injection and delivers the file with
/// <see cref="ActionContext.Download"/> or stores it with <c>IFileStorage</c>. It checks the permission to run the report
/// and reads the data with the permissions of the acting user.
/// </summary>
public interface IReportRunner
{
    /// <summary>
    /// Generates the report. <paramref name="options"/> are its options (null: the defaults); <paramref name="filters"/>
    /// are filters per dataset table and field (<c>[typeof(Customer)] = { ["No"] = "C0001|C0002" }</c>), the same ones the
    /// user types on the request page.
    /// </summary>
    Task<ReportOutput> RenderAsync<TReport>(ReportFormat format, object? options = null, IReadOnlyDictionary<Type, IReadOnlyDictionary<string, string>>? filters = null,
        CancellationToken cancellationToken = default) where TReport : ReportBase;
}

/// <summary>
/// Puts a report in a page's reports area: it opens the request page with the card's row (or the list selection) as a
/// filter on the dataset's first data item, whose table must be the page's (<c>DF0256</c>). Can be repeated for several
/// reports.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public abstract class PageReportAttribute : Attribute
{
    private protected PageReportAttribute(Type reportType) => ReportType = reportType;

    public Type ReportType { get; }

    /// <summary>Area of the action bar; "Reports" by default.</summary>
    public ActionArea Area { get; set; } = ActionArea.Reports;

    /// <summary>A button of its own instead of an entry in the area's menu.</summary>
    public bool Promoted { get; set; }

    /// <summary>The icon (<see cref="Pages.Icon"/> or an extension icon); <c>Icon.Printer</c> by default.</summary>
    [Pages.IconName]
    public string? Icon { get; set; }

    /// <summary>Button text; by default, the report's caption.</summary>
    public string? Caption { get; set; }
}

/// <summary>Puts the report <typeparamref name="TReport"/> in the page's reports area.</summary>
public sealed class PageReportAttribute<TReport> : PageReportAttribute where TReport : ReportBase
{
    public PageReportAttribute() : base(typeof(TReport)) { }
}

internal static class ReportExpressions
{
    /// <summary>The property of <c>x =&gt; x.Field</c>, allowing a conversion to object.</summary>
    public static PropertyInfo Property(System.Linq.Expressions.LambdaExpression selector, Type entityType)
    {
        var body = selector.Body is System.Linq.Expressions.UnaryExpression { NodeType: System.Linq.Expressions.ExpressionType.Convert } unary ? unary.Operand : selector.Body;
        if (body is System.Linq.Expressions.MemberExpression { Member: PropertyInfo property } && property.DeclaringType is not null
            && property.DeclaringType.IsAssignableFrom(entityType))
            return property;
        throw new ArgumentException($"'{selector}' must select a property of {entityType.Name}.", nameof(selector));
    }
}
