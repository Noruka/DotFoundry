using System.Globalization;
using System.Linq.Expressions;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Reports;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Reports;

/// <summary>Report read limits: the maximum number of rows (across all items) and the batch size.</summary>
public sealed record ReportLimits(int MaxRows = 100_000, int BatchSize = 1_000)
{
    /// <summary>How many parent rows are linked in one child item query (the size of its <c>IN</c>).</summary>
    public int ParentBatch { get; init; } = 500;
}

/// <summary>
/// Reads a report dataset through <see cref="TableService"/>, so the caller's permissions, computed fields, <c>%me</c>
/// and virtual tables all apply. Each top-level item is read in batches ordered by its key; each child item is read with
/// an <c>IN</c> on the link fields for a batch of parent rows (not one query per row) and distributed in memory. Then
/// the C# columns are computed and parents without rows in a <c>RequiredByParent</c> item are removed.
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

    /// <summary>Reads the children of some rows (and their children) and returns the rows left after <c>RequiredByParent</c>.</summary>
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
                // No values to link (every parent row has the field empty), so there are no children to read.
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

    /// <summary>All rows of an item that match its filters, in batches, up to <see cref="ReportLimits.MaxRows"/>.</summary>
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

    /// <summary>The request filters on an item (fields that allow it with <c>RequestFilters</c>; the rest are ignored).</summary>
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

    /// <summary>The item's <c>Where</c> clauses joined with AND, with the options passed as a constant to those that take them.</summary>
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

    /// <summary>Computes the C# columns of some rows, with the scope pointing at each one (for <c>Parent&lt;T&gt;()</c>).</summary>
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

    /// <summary>A child's distribution key: the link values, rendered as the same text on both sides.</summary>
    private static string LinkKey(IEnumerable<object?> values)
        => string.Join('\u001f', values.Select(v => Convert.ToString(v is Enum e ? Convert.ToInt64(e, CultureInfo.InvariantCulture) : v is IExtensibleEnum x ? x.Ordinal : v, CultureInfo.InvariantCulture)));

    private sealed class Replace(Dictionary<ParameterExpression, Expression> replacements) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => replacements.GetValueOrDefault(node) ?? node;
    }
}
