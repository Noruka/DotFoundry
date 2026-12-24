using DotFoundry.Data.Querying;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.Pages;
using DotFoundry.Runtime.Planning;
using DotFoundry.Runtime;
using DotFoundry.Security;
using DotFoundry.Tables;
using DotFoundry.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;

namespace DotFoundry.UI.Pages.Planning;

/// <summary>
/// What the calendar, Kanban and Gantt pages have in common: the current row, the card it opens, the FactBox pane, reading
/// the rows and saving a change with its error shown on the page.
/// </summary>
public abstract class PlanningViewBase : ComponentBase
{
    [Inject] protected IMetadataModelProvider Models { get; set; } = null!;
    [Inject] protected PlanningService Planning { get; set; } = null!;
    [Inject] protected IPermissions Permissions { get; set; } = null!;
    [Inject] protected PageNavigation Pages { get; set; } = null!;
    [Inject] protected PagePanes Panes { get; set; } = null!;

    [Parameter, EditorRequired] public PageMetadata Page { get; set; } = null!;
    /// <summary>Filters the page opens with (from the address or an action); added to its fixed filters.</summary>
    [Parameter] public IReadOnlyList<ListFilter>? Filters { get; set; }

    /// <summary>The card that opens a row; null if the page has none.</summary>
    protected PageMetadata? Card { get; private set; }
    /// <summary>The selected row, which the FactBoxes and the page actions follow.</summary>
    protected TableEntity? Current { get; set; }
    protected bool Busy { get; private set; }
    protected bool Editable { get; private set; }
    protected bool CanInsert { get; private set; }
    protected bool FactBoxOpen { get; private set; }
    protected string? Error { get; set; }

    protected bool HasFactBoxes => PageParts.Any(Page, PartArea.FactBox, Models.Current, Permissions);

    protected override async Task OnInitializedAsync()
    {
        Card = PageRoutes.CardFor(Models.Current, Page);
        Editable = Page.Layout.Planning!.Editable && Permissions.Can(Page.Table.ClrType, TablePermission.Modify);
        CanInsert = Permissions.Can(Page.Table.ClrType, TablePermission.Insert);
        FactBoxOpen = HasFactBoxes && Panes.IsOpen(Page.Name, PaneSide.FactBox);
        await LoadAsync();
    }

    /// <summary>Reads the rows and keeps the selection on the same one.</summary>
    protected abstract Task ReadAsync();

    /// <summary>The first read failed: the page shows no rows, instead of loading forever.</summary>
    protected abstract void ShowEmpty();

    protected async Task LoadAsync()
    {
        Busy = true;
        try
        {
            await ReadAsync();
        }
        catch (Exception ex) when (ex is PlatformException or ListQueryException or DbUpdateException)
        {
            Error = ex.Message;
            ShowEmpty();
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Saves a change; if it is rejected, the page shows why and the result is false.</summary>
    protected async Task<bool> TrySaveAsync(Func<Task> save)
    {
        Busy = true;
        Error = null;
        try
        {
            await save();
            return true;
        }
        catch (Exception ex) when (ex is PlatformException or FieldValidationException or DbUpdateException)
        {
            Error = UserErrors.SaveMessage(ex);
            return false;
        }
        finally
        {
            Busy = false;
        }
    }

    protected void OpenCard(TableEntity? row)
    {
        if (row is not null && Card is not null)
            Pages.OpenRecord(Card, row);
    }

    protected void ToggleFactBox()
    {
        FactBoxOpen = !FactBoxOpen;
        Panes.Set(Page.Name, PaneSide.FactBox, FactBoxOpen);
    }

    protected ActionTarget CurrentTarget()
        => ActionTarget.Rows(Page.Table, Current is null ? [] : [Current.SystemId]);

    protected async Task OnActionExecuted(ActionOutcome outcome)
    {
        Error = null;
        await LoadAsync();
    }
}
