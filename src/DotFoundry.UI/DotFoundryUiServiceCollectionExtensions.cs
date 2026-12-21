using BlazorBlueprint.Components;
using DotFoundry.UI.Services;
using Microsoft.Extensions.DependencyInjection;

namespace DotFoundry.UI;

public static class DotFoundryUiServiceCollectionExtensions
{
    /// <summary>Blazor Server with interactive components and Blazor Blueprint, with the default theme.</summary>
    public static IServiceCollection AddDotFoundryUi(this IServiceCollection services)
    {
        services.AddRazorComponents().AddInteractiveServerComponents();
        // Forwards the environments that run in their own container (DotFoundry:Hosting).
        services.AddDotFoundryEnvironmentGateway();
        // Blueprint texts in the user's language, with the platform translations; its guide requires registering this
        // before AddBlazorBlueprintComponents.
        services.AddScoped<IBbLocalizer, Services.DotFoundryBbLocalizer>();
        services.AddBlazorBlueprintComponents();
        // URL navigation between pages and each list's state: one per circuit (scoped in Blazor Server).
        services.AddScoped<PageNavigation>();
        services.AddScoped<PageRefresh>();
        services.AddScoped<ActionOutcomes>();
        services.AddScoped<ActionShortcuts>();
        services.AddScoped<ListStates>();
        services.AddScoped<DrillDowns>();
        services.AddScoped<RelationTexts>();
        services.AddScoped<WidgetNavigation>();
        // The rows a report is opened with from a list.
        services.AddScoped<ReportLaunches>();
        // State of each page's side panes (filters and FactBoxes), also per circuit.
        services.AddScoped<PagePanes>();
        services.AddScoped<CardFolds>();
        // Page inspection (Ctrl+Alt+F1): the page, record and filters currently shown.
        services.AddScoped<PageInspection>();
        // Public pages: per-IP limits and each circuit's visitor address.
        PublicPages.AddTo(services);
        // The brand icon must exist in the Lucide set the shell draws.
        services.AddSingleton<DotFoundry.Runtime.Branding.IIconCatalog, Branding.LucideIconCatalog>();
        services.AddScoped<VisitorAddress>();
        // Embedded page links: an API client requests them and EmbeddedPageHost redeems them.
        services.AddScoped<EmbedLinks>();
        services.AddSingleton<EmbedRedemptions>();
        services.AddSingleton<IEmbedClientCheck, ActiveEmbedClients>();
        services.AddScoped<DotFoundry.Pages.IEmbedLinks>(provider => provider.GetRequiredService<EmbedLinks>());
        return services;
    }
}
