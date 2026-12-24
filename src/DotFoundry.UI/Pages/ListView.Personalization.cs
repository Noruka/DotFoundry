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

/// <summary>The column order, width and visibility each user saves.</summary>
public partial class ListView
{
    /// <summary>
    /// The columns in personalized order, with visibility and width; null until personalization is read.
    /// </summary>
    private IReadOnlyList<DotFoundry.Runtime.Personalization.Personalized<PageFieldLayout>>? _columns;
    private DotFoundry.Runtime.Personalization.PagePersonalization _personalization = DotFoundry.Runtime.Personalization.PagePersonalization.Empty;
    private bool _personalizing;

    private async Task LoadPersonalizationAsync()
    {
        try
        {
            _personalization = await Personalization.LoadAsync(Page, Me.UserId);
        }
        catch (Exception ex) when (ex is DbUpdateException or Npgsql.PostgresException or InvalidOperationException)
        {
            _personalization = DotFoundry.Runtime.Personalization.PagePersonalization.Empty; // no personalization: as declared in code
        }
        _columns = DotFoundry.Runtime.Personalization.PersonalizedLayout.Columns(Page, _personalization);
        _groups = DotFoundry.Runtime.Personalization.PersonalizedLayout.VisibleGroups(Page, _personalization);
        ApplyColumnState();
    }

    /// <summary>
    /// Applies the personalization to the grid's column state: Blueprint reads a column's <c>Visible</c>, <c>Order</c>
    /// and <c>Width</c> only when registering it, and the state (including what ListStates remembers) wins afterwards.
    /// </summary>
    private void ApplyColumnState()
    {
        if (_columns is null) return;
        var columns = _state.Columns;
        columns.SyncColumns(_columns.Select(c => (c.Key, !c.Hidden)));
        for (var i = 0; i < _columns.Count; i++)
        {
            var column = _columns[i];
            columns.SetVisibility(column.Key, !column.Hidden);
            columns.SetWidth(column.Key, ColumnWidth(column));
            columns.ReorderColumn(column.Key, i);
        }
    }

    /// <summary>
    /// The user's width, else the page's, else one computed from the field (<see cref="ColumnWidths"/>): every column
    /// has a width, so the table scrolls horizontally instead of cutting columns when they do not fit.
    /// </summary>
    private string ColumnWidth(DotFoundry.Runtime.Personalization.Personalized<PageFieldLayout> column)
    {
        if (column.Width is { } width) return width;
        var field = Page.Field(column.Item.Property);
        return ColumnWidths.Css(column.Item.Width ?? ColumnWidths.Default(field, column.Item, Page.TextOrNull(column.Item.Caption) ?? field.Caption));
    }

    /// <summary>A header dragged elsewhere: the new order is saved as the user's personalization.</summary>
    private async Task ColumnMovedAsync((string ColumnId, int NewIndex) move)
    {
        if (_columns is null) return;
        var list = _columns.ToList();
        var moved = list.FindIndex(c => c.Key == move.ColumnId);
        if (moved < 0) return;
        var item = list[moved];
        list.RemoveAt(moved);
        list.Insert(Math.Clamp(move.NewIndex, 0, list.Count), item);
        _columns = list;
        await SaveColumnsAsync();
    }

    /// <summary>
    /// A header edge dragged: the width is saved as the user's personalization (on a page that cannot be personalized,
    /// or in a lookup, it lasts while the list is open).
    /// </summary>
    private async Task ColumnResizedAsync((string ColumnId, string Width) resize)
    {
        if (_columns is null || !Page.Personalizable || Picking) return;
        _columns = [.. _columns.Select(c => c.Key == resize.ColumnId ? c with { Width = resize.Width } : c)];
        await SaveColumnsAsync();
    }

    private async Task SaveColumnsAsync()
    {
        if (_columns is null || Me.UserId == Guid.Empty) return;
        try
        {
            var mine = await Personalization.ReadAsync(Page, DotFoundry.Runtime.Personalization.PersonalizationScope.User, Me.UserId.ToString());
            mine = mine with { Columns = [.. _columns.Select(c => new DotFoundry.Runtime.Personalization.PersonalizedItem(c.Key, c.Hidden, c.Width))] };
            await Personalization.SaveAsync(Page, DotFoundry.Runtime.Personalization.PersonalizationScope.User, Me.UserId.ToString(), mine);
        }
        catch (Exception ex) when (ex is PlatformException or DbUpdateException)
        {
            Toasts.Error(ex.Message, T("Personalization not saved"));
        }
    }
}
