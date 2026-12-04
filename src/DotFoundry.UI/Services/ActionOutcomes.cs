using BlazorBlueprint.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime.Actions;
using DotFoundry.UI.Shared;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.UI.Services;

/// <summary>
/// What an action or a wizard requested when it finished (shared by <c>PageActions</c> and <c>WizardView</c>): its
/// messages, text dialogs, pages to open, download and address.
/// </summary>
public sealed class ActionOutcomes(IMetadataModelProvider models, PageNavigation pages, DialogService dialogs, ToastService toasts,
    NavigationManager navigation, IJSRuntime js, ActionDownloads downloads, ICurrentUser user)
{
    /// <summary>Delivers <paramref name="outcome"/>; <paramref name="caption"/> titles the notices.</summary>
    public async Task DeliverAsync(ActionOutcome outcome, string caption)
    {
        foreach (var message in outcome.Messages)
            toasts.Info(message, caption);
        foreach (var dialog in outcome.Dialogs)
            await dialogs.OpenAsync<ActionTextDialog>(new Dictionary<string, object?> { [nameof(ActionTextDialog.Text)] = dialog.Text },
                new DialogOpenOptions { Title = dialog.Caption, Size = DialogSize.Large });
        foreach (var open in outcome.Opens)
        {
            var page = models.Current.Pages.FirstOrDefault(p => p.ClrType == open.PageType);
            if (page is null)
                toasts.Error(T("'{0}' is not an installed page.", open.PageType.Name), caption);
            else if (open.Defaults is { } defaults && page.Kind == PageKind.Card)
                pages.OpenNew(page, PageRoutes.Defaults(page.Table, defaults));
            else if (open.Defaults is { } wizardDefaults && page.Kind == PageKind.Wizard)
                pages.OpenList(page, PageRoutes.Defaults(page.Table, wizardDefaults));
            else if (open.Filters is { } filters && page.Kind != PageKind.Card)
                pages.OpenList(page, [.. filters.Where(f => page.Table.FindField(f.Key) is not null).Select(f => ListFilter.Of(page.Table.Field(f.Key).Key, f.Value))]);
            else
                pages.Open(page, open.SystemId);
        }
        // A file (Download): the browser downloads it without leaving the page (the response is an attachment).
        if (outcome.Download is { } download)
            navigation.NavigateTo(downloads.Issue(download, user.UserId), forceLoad: true);
        // An address (Hyperlink): another site's opens in a new tab; this site's (the Hangfire dashboard, another
        // environment) as a full load.
        if (outcome.Link is { } link)
        {
            // On Linux "/path" is also an absolute Uri (file:///path): only an http(s) address counts as another site.
            if (Uri.TryCreate(link, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https" && absolute.Host != new Uri(navigation.BaseUri).Host)
                await js.InvokeVoidAsync("open", link, "_blank", "noopener");
            else
                navigation.NavigateTo(link, forceLoad: true);
        }
    }
}
