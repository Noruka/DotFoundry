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

/// <summary>The automatic refresh of <c>RefreshWhile</c> and reading the rows again.</summary>
public partial class ListView
{
    private readonly CancellationTokenSource _poll = new();
    private bool _polling;

    /// <summary>
    /// If any shown row meets the page's RefreshWhile, the list is re-read after a while (without overwriting an
    /// edit).
    /// </summary>
    private void SchedulePoll(IReadOnlyList<TableEntity> items)
    {
        if (_polling || Page.Layout.RefreshWhen is not { } when || !items.Any(i => when(i)))
            return;
        _polling = true;
        _ = PollAsync();
    }

    private async Task PollAsync()
    {
        try
        {
            await Task.Delay(PageLayout.RefreshInterval, _poll.Token);
            await InvokeAsync(async () =>
            {
                _polling = false;
                if (_editing || _pending.Count > 0 || _modified.Count > 0 || _grid is null) return;
                _total = -1;
                await _grid.RefreshDataAsync();
            });
        }
        catch (OperationCanceledException) { }
    }

    private async Task RefreshAsync()
    {
        // Reloading means leaving the current rows: they are written first; inserted lines return to their place.
        if (!await LeaveLinesAsync(except: null))
            return;
        _lines.Clear();
        _total = -1;
        if (_grid is not null)
            await _grid.RefreshDataAsync();
    }
}
