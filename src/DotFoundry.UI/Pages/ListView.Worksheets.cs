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

/// <summary>What a <c>WorksheetPage</c> adds: a batch on top, always in edit mode and inline insert.</summary>
public partial class ListView
{
    /// <summary>
    /// Whether the page is a worksheet: always in edit mode, new lines at the end, batch on top and actions over the
    /// whole batch.
    /// </summary>
    private bool Worksheet => Page.Kind == PageKind.Worksheet;

    /// <summary>
    /// Whether "New" adds a line in the grid instead of opening a card: with DelayedInsert and in a worksheet.
    /// </summary>
    private bool InlineInsert => Page.DelayedInsert || Worksheet;

    /// <summary>The address filters that go to the grid: all of them except, in a worksheet, the batch one.</summary>
    private IReadOnlyList<ListFilter>? _gridFilters;

    /// <summary>The worksheet's open batch and the selectable ones.</summary>
    private string? _batch;
    private IReadOnlyList<string> _batches = [];

    /// <summary>
    /// No batch in the address: navigates to the right batch's address and renders nothing meanwhile.
    /// </summary>
    private bool _redirecting;

    /// <summary>The worksheet's fixed filters: the open batch and, with PerUser, the opening user's lines.</summary>
    private IReadOnlyList<ListFilter> WorksheetFilters => Worksheet ? DotFoundry.Runtime.Pages.WorksheetService.Filters(Page, _batch) : [];

    /// <summary>
    /// The worksheet's batches and the one to open: the address's; without it, the user's last opened one or the first,
    /// and then it navigates to its address (returns false: the page remounts with the batch). With no batches to
    /// choose from, the worksheet cannot be used.
    /// </summary>
    private async Task<bool> OpenBatchAsync()
    {
        if (DotFoundry.Runtime.Pages.WorksheetService.BatchField(Page) is not { } field)
            return true;
        try
        {
            _batches = await Worksheets.BatchesAsync(Page, Models.Current);
            if (_batch is not null && _batches.Contains(_batch, StringComparer.Ordinal))
            {
                if (!Embedded) await Worksheets.RememberAsync(Page, _batch);
                return true;
            }
            if (_batches.Count == 0)
            {
                _openError = T("There are no batches to open. Create one in {0} first.", field.Relation!.Table.Caption);
                return false;
            }
            var last = await Worksheets.LastBatchAsync(Page);
            var batch = last is not null && _batches.Contains(last, StringComparer.Ordinal) ? last : _batches[0];
            _redirecting = true;
            Pages.Replace(PageRoutes.For(Models.Current, Page, [ListFilter.Of(field.Key, batch), .. _gridFilters ?? []]));
            return false;
        }
        catch (PlatformException ex)
        {
            _openError = ex.Message;
            return false;
        }
    }

    /// <summary>Another batch: the current lines are written and it navigates to the chosen batch's address.</summary>
    private async Task ChangeBatchAsync(string? batch)
    {
        if (batch is null || batch == _batch || DotFoundry.Runtime.Pages.WorksheetService.BatchField(Page) is not { } field)
            return;
        if (!await LeaveLinesAsync(except: null))
            return;
        Pages.OpenList(Page, [ListFilter.Of(field.Key, batch), .. _gridFilters ?? []]);
    }
}
