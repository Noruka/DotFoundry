using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Reports;

/// <summary>
/// El dataset de un informe: los niveles de primer orden (<see cref="Item{T}"/>), cada uno con sus hijos. Cada tabla sale
/// una sola vez en el dataset, así los diseños la nombran por su tipo (<c>DF0251</c>).
/// </summary>
public sealed class DatasetBuilder<TOptions> where TOptions : class
{
    private readonly List<IDataItemBuilder> _items = [];

    internal DatasetBuilder() { }

    /// <summary>Un nivel de primer orden: todas las filas de la tabla que cumplen sus filtros, como un dataitem sin enlace.</summary>
    public DataItemBuilder<TOptions, T> Item<T>() where T : TableEntity
    {
        var item = new DataItemBuilder<TOptions, T>(null);
        _items.Add(item);
        return item;
    }

    internal IReadOnlyList<DataItemLayout> ToLayout() => [.. _items.Select(i => i.ToLayout())];
}

internal interface IDataItemBuilder
{
    DataItemLayout ToLayout();
}

/// <summary>
/// Un nivel del dataset sobre la tabla <typeparamref name="T"/>. Cada método devuelve el mismo
/// nivel para encadenar; <see cref="Item{TChild}"/> devuelve el nivel hijo.
/// </summary>
public sealed class DataItemBuilder<TOptions, T> : IDataItemBuilder where TOptions : class where T : TableEntity
{
    private readonly LambdaExpression? _link;
    private readonly List<LambdaExpression> _where = [];
    private readonly List<LambdaExpression> _requestFilters = [];
    private readonly List<(LambdaExpression Field, bool Descending)> _orderBy = [];
    private readonly List<LambdaExpression> _columns = [];
    private readonly List<ReportComputeLayout> _computed = [];
    private readonly List<IDataItemBuilder> _children = [];
    private int? _take;
    private string? _caption;
    private bool _printOnlyIfDetail;

    internal DataItemBuilder(LambdaExpression? link) => _link = link;

    /// <summary>Filtro fijo en LINQ; se traduce a SQL.</summary>
    public DataItemBuilder<TOptions, T> Where(Expression<Func<T, bool>> condition) { _where.Add(condition); return this; }

    /// <summary>Filtro que depende de las opciones de la petición (<c>(o, e) =&gt; e.PostingDate &gt;= o.From</c>); se traduce a SQL.</summary>
    public DataItemBuilder<TOptions, T> Where(Expression<Func<TOptions, T, bool>> condition) { _where.Add(condition); return this; }

    /// <summary>
    /// Campos que el usuario puede filtrar en la petición con la sintaxis de filtros, como <c>RequestFilterFields</c>: salen en la
    /// pestaña de filtros del nivel y en la dirección (<c>?Customer.No=C0001</c>).
    /// </summary>
    public DataItemBuilder<TOptions, T> RequestFilters(params Expression<Func<T, object?>>[] fields) { _requestFilters.AddRange(fields); return this; }

    /// <summary>Orden de las filas del nivel; se puede llamar varias veces (el primero manda). Sin orden, por la clave primaria.</summary>
    public DataItemBuilder<TOptions, T> OrderBy(Expression<Func<T, object?>> field, bool descending = false) { _orderBy.Add((field, descending)); return this; }

    /// <summary>Como mucho tantas filas del nivel (por cada fila del padre en un nivel hijo).</summary>
    public DataItemBuilder<TOptions, T> Take(int rows) { _take = rows; return this; }

    /// <summary>Caption del nivel en los diseños por defecto (el título de su tabla o de su hoja); por defecto, el de la tabla.</summary>
    public DataItemBuilder<TOptions, T> Caption(string caption) { _caption = caption; return this; }

    /// <summary>
    /// Las columnas del nivel en los diseños por defecto y en «todas las columnas» de un diseño propio, en ese orden. Sin
    /// declararlas: los campos de la tabla que no son de sistema, archivos ni obsoletos, y después las calculadas.
    /// </summary>
    public DataItemBuilder<TOptions, T> Columns(params Expression<Func<T, object?>>[] fields) { _columns.AddRange(fields); return this; }

    /// <summary>
    /// Una fila del padre sale solo si tiene filas en este nivel (aquí se declara en
    /// el hijo, que es quien lo decide).
    /// </summary>
    public DataItemBuilder<TOptions, T> RequiredByParent(bool required = true) { _printOnlyIfDetail = required; return this; }

    /// <summary>
    /// Una columna calculada en C# para cada fila: su tipo
    /// es el que devuelve la función, y así se pinta y se exporta (un <c>int</c> sale como número en Excel). Los diseños la
    /// nombran por <paramref name="name"/>, que es también su caption.
    /// </summary>
    public DataItemBuilder<TOptions, T> Compute<TValue>(string name, Func<T, TValue> value)
    {
        _computed.Add(new ReportComputeLayout(name, typeof(TValue), (_, row) => value((T)row), null));
        return this;
    }

    /// <summary>Como <see cref="Compute{TValue}(string, Func{T, TValue})"/>, con las opciones de la petición.</summary>
    public DataItemBuilder<TOptions, T> Compute<TValue>(string name, Func<TOptions, T, TValue> value)
    {
        _computed.Add(new ReportComputeLayout(name, typeof(TValue), (scope, row) => value((TOptions)scope.OptionsObject, (T)row), null));
        return this;
    }

    /// <summary>
    /// Una columna calculada que necesita datos (<see cref="ReportScope.Data"/>, la fila del padre, quién ejecuta). Su tipo es el
    /// del <c>Task</c> que devuelve. Se calcula fila a fila: para muchas filas, mejor un FlowField o un nivel hijo.
    /// </summary>
    public DataItemBuilder<TOptions, T> ComputeAsync<TValue>(string name, Func<ReportScope<TOptions>, T, Task<TValue>> value)
    {
        _computed.Add(new ReportComputeLayout(name, typeof(TValue), null, async (scope, row) => await value((ReportScope<TOptions>)scope, (T)row)));
        return this;
    }

    /// <summary>
    /// Un nivel hijo, enlazado con este por igualdades de campos (<c>(c, e) =&gt; e.CustomerNo == c.No</c>, como
    /// <c>DataItemLink</c>): por cada fila de este nivel, las filas del hijo que cumplen el enlace. El motor las lee en lotes,
    /// una consulta por lote de filas del padre.
    /// </summary>
    public DataItemBuilder<TOptions, TChild> Item<TChild>(Expression<Func<T, TChild, bool>> link) where TChild : TableEntity
    {
        var child = new DataItemBuilder<TOptions, TChild>(link);
        _children.Add(child);
        return child;
    }

    DataItemLayout IDataItemBuilder.ToLayout() => new(
        typeof(T), _caption, _link, _where, _requestFilters, _orderBy, _take, _columns, _computed, [.. _children.Select(c => c.ToLayout())], _printOnlyIfDetail);
}

/// <summary>
/// Un nivel del dataset tal como se declaró. Las expresiones las analiza el compilador de metadatos (<c>DF0251</c>, <c>DF0254</c>)
/// y el motor las traduce a SQL.
/// </summary>
public sealed record DataItemLayout(
    Type EntityType,
    string? CaptionKey,
    LambdaExpression? Link,
    IReadOnlyList<LambdaExpression> Where,
    IReadOnlyList<LambdaExpression> RequestFilters,
    IReadOnlyList<(LambdaExpression Field, bool Descending)> OrderBy,
    int? Take,
    IReadOnlyList<LambdaExpression> Columns,
    IReadOnlyList<ReportComputeLayout> Computed,
    IReadOnlyList<DataItemLayout> Children,
    bool RequiredByParent);

/// <summary>
/// Una columna calculada: su nombre (y caption), el tipo que devuelve y la función, síncrona o asíncrona. Las funciones reciben
/// el ámbito del informe y la fila.
/// </summary>
public sealed record ReportComputeLayout(string Name, Type ValueType, Func<ReportScope, object, object?>? Value, Func<ReportScope, object, Task<object?>>? ValueAsync);

/// <summary>Una columna de un diseño: un campo de una tabla del dataset o una columna calculada de su nivel (por nombre).</summary>
public sealed record ReportColumnRef(Type EntityType, PropertyInfo? Property, string? Computed)
{
    public static ReportColumnRef Of(Type entityType, LambdaExpression field) => new(entityType, ReportExpressions.Property(field, entityType), null);

    public static ReportColumnRef Named(Type entityType, string computed) => new(entityType, null, computed);

    public override string ToString() => Property?.Name ?? Computed ?? "?";
}
