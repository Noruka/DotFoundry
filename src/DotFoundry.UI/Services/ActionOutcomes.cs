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
/// Lo que una acción o un asistente pidió al terminar (03/12/2026, sacado de <c>PageActions</c> para que lo use también
/// <c>WizardView</c>): sus mensajes, sus diálogos de texto, las páginas que abre, la descarga y la dirección.
/// </summary>
public sealed class ActionOutcomes(IMetadataModelProvider models, PageNavigation pages, DialogService dialogs, ToastService toasts,
    NavigationManager navigation, IJSRuntime js, ActionDownloads downloads, ICurrentUser user)
{
    /// <summary>Entrega <paramref name="outcome"/>; <paramref name="caption"/> titula los avisos.</summary>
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
        // Un archivo (Download): el navegador lo descarga sin salir de la página (la respuesta es un adjunto).
        if (outcome.Download is { } download)
            navigation.NavigateTo(downloads.Issue(download, user.UserId), forceLoad: true);
        // Una dirección (Hyperlink): la de otro sitio en otra pestaña; la de este (el panel de Hangfire, otro entorno), entera.
        if (outcome.Link is { } link)
        {
            // En Linux «/ruta» también es una Uri absoluta (file:///ruta): solo cuenta como otro sitio una dirección http(s).
            if (Uri.TryCreate(link, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https" && absolute.Host != new Uri(navigation.BaseUri).Host)
                await js.InvokeVoidAsync("open", link, "_blank", "noopener");
            else
                navigation.NavigateTo(link, forceLoad: true);
        }
    }
}
