using System.Reflection;
using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Reports;

/// <summary>
/// Marca una clase como informe (13/11/2026). <paramref name="name"/> es su
/// identidad en el entorno y su dirección (<c>/reports/customer-statement</c>): minúsculas, cifras, <c>-</c> y <c>_</c>, de
/// 1 a 50 caracteres, sin repetirse entre extensiones (<c>DF0250</c>). Con una categoría de uso sale en el buscador
/// (Ctrl+K), como una página.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ReportAttribute(string name, UsageCategory category = UsageCategory.None) : Attribute
{
    public string Name { get; } = name;

    public UsageCategory Category { get; } = category;

    /// <summary>
    /// Siempre en segundo plano: el resultado va a la bandeja de informes del usuario en vez de descargarse al momento.
    /// Para informes que tardan (muchas filas, cálculos con consultas). Sin él, el usuario puede elegirlo en la petición.
    /// </summary>
    public bool Background { get; set; }
}

/// <summary>Las opciones de un informe que no pide nada: su petición solo tiene los filtros y el formato.</summary>
public sealed class NoReportOptions;

/// <summary>
/// Base común de los informes; la usa el compilador de metadatos. Un informe deriva de <see cref="ReportDefinition{TOptions}"/>
/// (con opciones) o de <see cref="ReportDefinition"/> (sin ellas).
/// </summary>
public abstract class ReportBase
{
    /// <summary>La clase de las opciones: una tabla virtual sin origen o <see cref="NoReportOptions"/>.</summary>
    public abstract Type OptionsType { get; }

    /// <summary>Ejecuta <c>Dataset</c>, <c>Pdf</c> y <c>Excel</c> y devuelve la declaración; lo llama el compilador de metadatos.</summary>
    public abstract ReportLayout BuildLayout();
}

/// <summary>
/// Un informe con opciones: <typeparamref name="TOptions"/> es una tabla virtual sin origen
/// (<c>[Table("x", Type = TableType.Virtual)]</c>), igual que las opciones de una acción. Declara el dataset (qué filas lee,
/// <see cref="Dataset"/>) y, si quiere, un diseño PDF (<see cref="Pdf"/>) y uno Excel (<see cref="Excel"/>); sin ellos sale uno
/// por defecto con las columnas del dataset.
/// </summary>
public abstract class ReportDefinition<TOptions> : ReportBase where TOptions : class
{
    public sealed override Type OptionsType => typeof(TOptions);

    /// <summary>Qué filas lee el informe: un árbol de tablas enlazadas.</summary>
    protected abstract void Dataset(DatasetBuilder<TOptions> dataset);

    /// <summary>El diseño PDF. Sin declararlo, una tabla por cada nivel del dataset.</summary>
    protected virtual void Pdf(PdfLayout<TOptions> pdf) => pdf.Default();

    /// <summary>El diseño Excel. Sin declararlo, una hoja por cada nivel del dataset.</summary>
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

/// <summary>Un informe sin opciones: la petición solo tiene los filtros del dataset y el formato.</summary>
public abstract class ReportDefinition : ReportDefinition<NoReportOptions>;

/// <summary>
/// Lo que ve el código de un informe mientras se ejecuta (las columnas calculadas asíncronas y los textos del diseño):
/// las opciones, los datos de su unidad de trabajo, quién lo ejecuta y la fila de cada nivel padre.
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

    /// <summary>Las opciones sin tipo; el código usa <see cref="ReportScope{TOptions}.Options"/>.</summary>
    public object OptionsObject { get; }

    /// <summary>Consultas dentro de la transacción del informe (de solo lectura: se revierte al terminar).</summary>
    public IDataContext Data { get; }

    public ICurrentUser User { get; }

    /// <summary>La empresa en la que se ejecuta el informe.</summary>
    public string? CompanyName { get; }

    /// <summary>El momento en que empezó el informe (el mismo para todas las filas).</summary>
    public DateTimeOffset Now { get; }

    public CancellationToken CancellationToken { get; }

    /// <summary>La fila actual del nivel padre de la tabla <typeparamref name="TParent"/>, o null si no hay (o no es un padre).</summary>
    public TParent? Parent<TParent>() where TParent : TableEntity => (TParent?)_parents(typeof(TParent));
}

/// <summary>El ámbito de un informe con sus opciones tipadas.</summary>
public sealed class ReportScope<TOptions>(TOptions options, IDataContext data, ICurrentUser user, string? companyName, DateTimeOffset now, Func<Type, TableEntity?> parents, CancellationToken cancellationToken)
    : ReportScope(options, data, user, companyName, now, parents, cancellationToken) where TOptions : class
{
    public TOptions Options { get; } = options;
}

/// <summary>Resultado inmutable de <c>BuildLayout</c>: lo que el compilador valida y el motor de informes ejecuta.</summary>
public sealed record ReportLayout(Type OptionsType, IReadOnlyList<DataItemLayout> Items, PdfDocumentLayout Pdf, ExcelWorkbookLayout Excel);

/// <summary>Formato de salida de un informe.</summary>
public enum ReportFormat
{
    Pdf,
    Excel,
}

/// <summary>Un informe ya generado: el archivo y cuántas filas leyó.</summary>
public sealed record ReportOutput(string FileName, string ContentType, byte[] Content, int Rows)
{
    /// <summary>Como el archivo de una acción, para entregarlo con <see cref="ActionContext.Download"/>.</summary>
    public ActionFile ToFile() => new(FileName, ContentType, Content);
}

/// <summary>
/// Genera informes desde código (13/11/2026): una acción lo pide por inyección de
/// dependencias y entrega el archivo con <see cref="ActionContext.Download"/> o lo guarda con <c>IFileStorage</c>. Comprueba
/// el permiso de ejecutar el informe y lee los datos con los permisos de quien actúa.
/// </summary>
public interface IReportRunner
{
    /// <summary>
    /// Genera el informe. <paramref name="options"/> son sus opciones (null: los valores por defecto); <paramref name="filters"/>
    /// son filtros por tabla del dataset y campo (<c>[typeof(Customer)] = { ["No"] = "C0001|C0002" }</c>), los mismos
    /// que el usuario escribe en la petición.
    /// </summary>
    Task<ReportOutput> RenderAsync<TReport>(ReportFormat format, object? options = null, IReadOnlyDictionary<Type, IReadOnlyDictionary<string, string>>? filters = null,
        CancellationToken cancellationToken = default) where TReport : ReportBase;
}

/// <summary>
/// Pone un informe en el área de informes de una página (13/11/2026): lo abre
/// con la petición y con la fila de la ficha (o la selección de la lista) como filtro del primer nivel del dataset, cuya
/// tabla debe ser la de la página (<c>DF0256</c>). Se puede repetir para varios informes.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class PageReportAttribute(Type reportType) : Attribute
{
    public Type ReportType { get; } = reportType;

    /// <summary>Área de la barra de acciones; por defecto, «Reports».</summary>
    public ActionArea Area { get; set; } = ActionArea.Reports;

    /// <summary>Botón propio en vez de entrada del menú del área.</summary>
    public bool Promoted { get; set; }

    /// <summary>Icono de Lucide; por defecto <c>printer</c>.</summary>
    public string? Icon { get; set; }

    /// <summary>Texto del botón; por defecto, el caption del informe.</summary>
    public string? Caption { get; set; }
}

internal static class ReportExpressions
{
    /// <summary>La propiedad de <c>x =&gt; x.Campo</c>, admitiendo la conversión a object.</summary>
    public static PropertyInfo Property(System.Linq.Expressions.LambdaExpression selector, Type entityType)
    {
        var body = selector.Body is System.Linq.Expressions.UnaryExpression { NodeType: System.Linq.Expressions.ExpressionType.Convert } unary ? unary.Operand : selector.Body;
        if (body is System.Linq.Expressions.MemberExpression { Member: PropertyInfo property } && property.DeclaringType is not null
            && property.DeclaringType.IsAssignableFrom(entityType))
            return property;
        throw new ArgumentException($"'{selector}' must select a property of {entityType.Name}.", nameof(selector));
    }
}
