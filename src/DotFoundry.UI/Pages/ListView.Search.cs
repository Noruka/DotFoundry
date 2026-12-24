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

/// <summary>The search box over the searchable columns.</summary>
public partial class ListView
{
    private bool _searchOpen;
    private string? _search;
    private ElementReference? _searchInput;
    private bool _focusSearch;
    private IReadOnlyList<string>? _searchFields;

    /// <summary>
    /// Where the search looks: the <c>SearchIn</c> fields or the visible columns (including page extensions' ones),
    /// only searchable ones. Empty if the list has no search (<c>Searchable(false)</c>).
    /// </summary>
    private IReadOnlyList<string> SearchFields()
    {
        if (!Page.Layout.Searchable)
            return [];
        if (Page.Layout.SearchIn is { } declared)
            return _searchFields ??= [.. declared.Select(p => Page.Table.Field(p).Key)];
        var columns = _columns is null ? Page.Layout.Columns : _columns.Where(c => !c.Hidden).Select(c => c.Item);
        return [.. columns.Select(c => Page.Field(c.Property)).Where(f => f.IsSearchable).Select(f => f.Key).Distinct()];
    }

    private void OpenSearch()
    {
        _searchOpen = true;
        _focusSearch = true;
    }

    private async Task SearchAsync(string? text)
    {
        if (string.Equals(text?.Trim(), _search?.Trim(), StringComparison.Ordinal)) return;
        _search = string.IsNullOrWhiteSpace(text) ? null : text;
        if (!Embedded && !Picking) States.KeepSearch(Page.Name, _search);
        // A new search: from the first page, with a new count and without "all matching".
        _state.Pagination.CurrentPage = 1;
        _allMatching = false;
        await RefreshAsync();
    }

    private async Task SearchKeyAsync(KeyboardEventArgs e)
    {
        if (e.Key == "Escape")
            await CloseSearchAsync();
    }

    /// <summary>Escape or the X: clears the search and closes the box.</summary>
    private async Task CloseSearchAsync()
    {
        _searchOpen = false;
        await SearchAsync(null);
    }
}
