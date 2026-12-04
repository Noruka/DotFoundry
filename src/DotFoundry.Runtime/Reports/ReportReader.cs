using System.Globalization;
using System.Linq.Expressions;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Reports;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Reports;

/// <summary>Límites de la lectura de un informe: cuántas filas como mucho (de todos los niveles) y el tamaño de cada lote.</summary>
public sealed record ReportLimits(int MaxRows = 100_000, int BatchSize = 1_000)
{
    /// <summary>Cuántas filas padre se enlazan en una consulta de un nivel hijo (el tamaño de su <c>IN</c>).</summary>
    public int ParentBatch { get; init; } = 500;
}

/// <summary>
/// Lee el dataset de un informe (13/11/2026) con <see cref="TableService"/>, así que valen los permisos de quien lo ejecuta,
/// los campos calculados, <c>%me</c> y las tablas virtuales. Cada nivel de primer orden se lee por lotes ordenados por su
/// clave; cada nivel hijo se lee con un <c>IN</c> sobre los campos del enlace para un lote de filas padre (no una consulta por
/// fila) y se reparte en memoria. Después se calculan las columnas en C# y se quitan los padres sin filas en un nivel
/// <c>RequiredByParent</c>.
/// </summary>
public sealed class ReportReader(TableService tables, ReportLimits limits)
{
    public async Task ReadAsync(ReportData data, CancellationToken cancellationToken)
    {
        var count = 0;
        var roots = new Dictionary<ReportItemMetadata, IReadOnlyList<ReportRow>>();
        foreach (var item in data.Report.Items)
        {
            var filters = Filters(item, data.Request);
            if (data.Request.Records is { } records && item == data.Report.Items[0])
                filters.Add(TableService.BySystemId(item.Table, records));
            var entities = await ReadAllAsync(item, filters, Condition(item, data.Options), item.Take, () => count, cancellationToken);
            count += entities.Count;
            var rows = entities.Select(e => new ReportRow(item, e, null)).ToList();
            await ComputeAsync(data, rows, cancellationToken);
            roots[item] = await ChildrenAsync(data, item, rows, c => count += c, () => count, cancellationToken);
        }
        data.Roots = roots;
        data.RowCount = count;
    }

    /// <summary>Lee los hijos de unas filas (y los de sus hijos) y devuelve las filas que quedan tras <c>RequiredByParent</c>.</summary>
    private async Task<IReadOnlyList<ReportRow>> ChildrenAsync(ReportData data, ReportItemMetadata item, List<ReportRow> rows, Action<int> add, Func<int> count, CancellationToken cancellationToken)
    {
        IReadOnlyList<ReportRow> result = rows;
        foreach (var child in item.Children)
        {
            foreach (var batch in result.Chunk(limits.ParentBatch))
            {
                var filters = Filters(child, data.Request);
                foreach (var (field, parentField) in child.Link)
                {
                    var values = batch.Select(p => parentField.GetValue(p.Entity)).Where(v => v is not null).Distinct().Cast<object>().ToList();
                    filters.Add(new ListFilter(field.Key, ListOperator.In, values));
                }
                // Sin valores que enlazar (todas las filas padre con el campo vacío), no hay hijos que leer.
                var entities = child.Link.Count > 0 && filters.Any(f => f.Operator == ListOperator.In && f.Value is ICollection<object> { Count: 0 })
                    ? []
                    : await ReadAllAsync(child, filters, Condition(child, data.Options), null, count, cancellationToken);
                var byLink = entities.ToLookup(e => LinkKey(child.Link.Select(l => l.Field.GetValue(e))));
                foreach (var parent in batch)
                {
                    var own = byLink[LinkKey(child.Link.Select(l => l.ParentField.GetValue(parent.Entity)))];
                    if (child.Take is { } take) own = own.Take(take);
                    var rowsOfParent = own.Select(e => new ReportRow(child, e, parent)).ToList();
                    add(rowsOfParent.Count);
                    await ComputeAsync(data, rowsOfParent, cancellationToken);
                    parent.SetChildren(child, await ChildrenAsync(data, child, rowsOfParent, add, count, cancellationToken));
                }
            }
            if (child.RequiredByParent)
                result = [.. result.Where(r => r.ChildrenOf(child).Count > 0)];
        }
        return result;
    }

    /// <summary>Todas las filas de un nivel que cumplen sus filtros, por lotes, sin pasar de <see cref="ReportLimits.MaxRows"/>.</summary>
    private async Task<List<TableEntity>> ReadAllAsync(ReportItemMetadata item, IReadOnlyList<ListFilter> filters, ListCondition? condition, int? take, Func<int> count, CancellationToken cancellationToken)
    {
        var rows = new List<TableEntity>();
        var sort = item.OrderBy.Select(o => new ListSort(o.Field.Key, o.Descending)).ToList();
        while (true)
        {
            var size = take is { } t ? Math.Min(limits.BatchSize, t - rows.Count) : limits.BatchSize;
            if (size <= 0) break;
            var page = await tables.ListAsync(item.Table, new ListQuery { Filters = filters, Condition = condition, Sort = sort, Skip = rows.Count, Take = size }, count: false, cancellationToken);
            rows.AddRange(page.Items);
            if (count() + rows.Count > limits.MaxRows)
                throw new PlatformException(T("The report reads more than {0} rows. Narrow it down with the filters of the request.", limits.MaxRows.ToString("N0", CultureInfo.CurrentCulture)));
            if (page.Items.Count < size) break;
        }
        return rows;
    }

    /// <summary>Los filtros de la petición sobre un nivel (los campos que lo admiten con <c>RequestFilters</c>; el resto se ignora).</summary>
    private static List<ListFilter> Filters(ReportItemMetadata item, ReportRequest request)
    {
        var filters = new List<ListFilter>();
        foreach (var (key, text) in request.FiltersOf(item.Table.ClrType))
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            var field = item.Table.FindField(key) ?? throw new PlatformException(T("The report cannot filter {0} by '{1}'.", item.Caption, key));
            filters.Add(ListFilter.Of(field.Key, text));
        }
        return filters;
    }

    /// <summary>Los <c>Where</c> del nivel unidos con Y, con las opciones como constante en los que las reciben.</summary>
    internal static ListCondition? Condition(ReportItemMetadata item, object options)
    {
        if (item.Where.Count == 0)
            return null;
        return (entity, _) =>
        {
            Expression? all = null;
            foreach (var lambda in item.Where)
            {
                var replacements = new Dictionary<ParameterExpression, Expression> { [lambda.Parameters[^1]] = entity };
                if (lambda.Parameters.Count == 2)
                    replacements[lambda.Parameters[0]] = Expression.Constant(options, lambda.Parameters[0].Type);
                var body = new Replace(replacements).Visit(lambda.Body);
                all = all is null ? body : Expression.AndAlso(all, body);
            }
            return all!;
        };
    }

    /// <summary>Calcula las columnas en C# de unas filas, con el ámbito apuntando a cada una (para <c>Parent&lt;T&gt;()</c>).</summary>
    private static async Task ComputeAsync(ReportData data, IReadOnlyList<ReportRow> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0 || rows[0].Item.Computed.Count == 0)
            return;
        foreach (var row in rows)
        {
            data.Current = row;
            foreach (var compute in row.Item.Computed)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var value = compute.Value is not null
                    ? compute.Value(data.Scope, row.Entity)
                    : await compute.ValueAsync!(data.Scope, row.Entity);
                row.SetComputed(compute.Name, value);
            }
        }
        data.Current = null;
    }

    /// <summary>La clave de reparto de un hijo: los valores del enlace, con el mismo texto a ambos lados.</summary>
    private static string LinkKey(IEnumerable<object?> values)
        => string.Join('\u001f', values.Select(v => Convert.ToString(v is Enum e ? Convert.ToInt64(e, CultureInfo.InvariantCulture) : v is IExtensibleEnum x ? x.Ordinal : v, CultureInfo.InvariantCulture)));

    private sealed class Replace(Dictionary<ParameterExpression, Expression> replacements) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => replacements.GetValueOrDefault(node) ?? node;
    }
}
