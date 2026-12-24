using BlazorBlueprint.Components;
using BlazorBlueprint.Primitives;
using BlazorBlueprint.Primitives.DataGrid;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.Pages;
using DotFoundry.Runtime.Personalization;
using DotFoundry.Security;
using DotFoundry.Tables;
using DotFoundry.UI.Services;
using DotFoundry.UI.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.UI.Pages;

/// <summary>The totals bar (<c>Total()</c>, <c>ShowCount()</c>), over the whole list and over the selection.</summary>
public partial class ListView
{
    /// <summary>The columns with a total, in list order.</summary>
    private IReadOnlyList<ListTotals.Total> _totals = [];
    private IReadOnlyList<decimal?> _totalValues = [];
    private IReadOnlyList<decimal?>? _selectionTotals;
    private bool _totalsLoading;
    /// <summary>The last read's query without sort or range: totals are computed over exactly what is shown.</summary>
    private ListQuery? _totalsQuery;
    private int _totalsVersion;

    /// <summary>Recalculates the filter's totals (and the selection's, if rows are marked) in the background.</summary>
    private async Task RefreshTotalsAsync(ListQuery query)
    {
        if (_totals.Count == 0) return;
        _totalsQuery = query with { Skip = 0, Take = null, Sort = [] };
        var version = ++_totalsVersion;
        _totalsLoading = true;
        try
        {
            var values = TemporaryRows is { } temporary
                ? await Tables.TotalsInMemoryAsync(Page.Table, temporary, _totalsQuery, [.. _totals.Select(t => (t.Field, t.Kind))])
                : await Tables.TotalsAsync(Page.Table, _totalsQuery, [.. _totals.Select(t => (t.Field, t.Kind))]);
            if (version != _totalsVersion) return;
            _totalValues = values;
        }
        catch (Exception ex) when (ex is PlatformException or ListQueryException)
        {
            _totalValues = [];
        }
        finally
        {
            if (version == _totalsVersion) _totalsLoading = false;
        }
        await RefreshSelectionTotalsAsync();
    }

    /// <summary>
    /// The totals of the marked rows; none with "all matching" or no selection (those are the filter's).
    /// </summary>
    private async Task RefreshSelectionTotalsAsync()
    {
        if (_totals.Count == 0 || _totalsQuery is null) return;
        if (_allMatching || _selection.Count == 0)
        {
            _selectionTotals = null;
            return;
        }
        var ids = _selection.Where(id => !_pending.Contains(id)).ToList();
        try
        {
            _selectionTotals = TemporaryRows is { } temporary
                ? await Tables.TotalsInMemoryAsync(Page.Table, temporary, _totalsQuery, [.. _totals.Select(t => (t.Field, t.Kind))], ids)
                : await Tables.TotalsAsync(Page.Table, _totalsQuery, [.. _totals.Select(t => (t.Field, t.Kind))], ids);
        }
        catch (Exception ex) when (ex is PlatformException or ListQueryException)
        {
            _selectionTotals = null;
        }
    }
}
