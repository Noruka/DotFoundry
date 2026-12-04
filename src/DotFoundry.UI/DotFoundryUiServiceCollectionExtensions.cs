using BlazorBlueprint.Components;
using DotFoundry.UI.Services;
using Microsoft.Extensions.DependencyInjection;

namespace DotFoundry.UI;

public static class DotFoundryUiServiceCollectionExtensions
{
    /// <summary>Blazor Server con componentes interactivos y Blazor Blueprint, con el tema por defecto.</summary>
    public static IServiceCollection AddDotFoundryUi(this IServiceCollection services)
    {
        services.AddRazorComponents().AddInteractiveServerComponents();
        // Los textos de Blueprint en el idioma del usuario (punto 17), con las traducciones de la plataforma; su guía pide
        // registrarlo antes de AddBlazorBlueprintComponents.
        services.AddScoped<IBbLocalizer, Services.DotFoundryBbLocalizer>();
        services.AddBlazorBlueprintComponents();
        // Navegación entre páginas por URL y el estado de cada lista: uno por circuito (scoped en Blazor Server).
        services.AddScoped<PageNavigation>();
        services.AddScoped<ActionOutcomes>();
        services.AddScoped<ListStates>();
        services.AddScoped<DrillDowns>();
        services.AddScoped<WidgetNavigation>();
        // Las filas con las que se abre un informe desde una lista (13/11/2026).
        services.AddScoped<ReportLaunches>();
        // Estado de los paneles laterales (filtros y FactBoxes) de cada página, también por circuito.
        services.AddScoped<PagePanes>();
        services.AddScoped<CardFolds>();
        // La inspección de página (Ctrl+Alt+F1): la página, el registro y los filtros que se muestran ahora.
        services.AddScoped<PageInspection>();
        // Páginas públicas: límites por dirección IP y la dirección del visitante de cada circuito.
        PublicPages.AddTo(services);
        // La marca de la aplicación (nombre e icono de la cabecera; 25/11/2026).
        services.AddOptions<BrandingOptions>().BindConfiguration(BrandingOptions.Section);
        services.AddScoped<VisitorAddress>();
        // Enlaces de páginas incrustadas (13/11/2026): los pide un cliente de la API y los canjea EmbeddedPageHost.
        services.AddScoped<EmbedLinks>();
        services.AddScoped<DotFoundry.Pages.IEmbedLinks>(provider => provider.GetRequiredService<EmbedLinks>());
        return services;
    }
}
