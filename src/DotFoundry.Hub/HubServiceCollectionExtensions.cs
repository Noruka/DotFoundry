using Dynasoft.Hub.Sdk;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenIddict.Validation.AspNetCore;
using DotFoundry.Runtime.Licensing;
using DotFoundry.Security;

namespace DotFoundry.Hub;

public static class HubServiceCollectionExtensions
{
    /// <summary>
    /// Conecta la plataforma con Dynasoft Hub si <c>DotFoundry:Identity:Mode</c> es <c>Hub</c> (24/11/2026); si no, no hace
    /// nada y todo sigue siendo local. Se llama después de <c>AddDotFoundrySecurity</c>. Registra el licenciador (latido de
    /// los entornos), el inicio de sesión contra el Hub con usuarios sombra, los tokens del Hub en la API, los avisos y
    /// los eventos de uso con su cola en PostgreSQL. La configuración mínima es la de la guía del Hub (26/11/2026):
    /// <c>Hub:ProductKey</c>, la credencial <c>Hub:Credential</c> y los secretos; si el Hub no responde, el host arranca igual.
    /// </summary>
    public static IHostApplicationBuilder AddDotFoundryHub(this IHostApplicationBuilder builder, string connectionStringName = "dotfoundry")
    {
        var identity = new PlatformIdentityOptions();
        builder.Configuration.GetSection(PlatformIdentityOptions.Section).Bind(identity);
        if (identity.Mode != IdentityMode.Hub) return builder;

        var services = builder.Services;
        var settings = new HubSettings();
        builder.Configuration.GetSection(HubSettings.Section).Bind(settings);
        services.AddSingleton(settings);

        // Guía del Hub (26/11/2026): el producto base es Hub:ProductKey; sin él, DotFoundry:Licensing:BaseProduct o «dotfoundry».
        // Nada de direcciones del Hub, autoridad ni proyecto: el SDK los busca en el Discovery al primer uso.
        var licensing = services.FirstOrDefault(d => d.ServiceType == typeof(LicensingOptions))?.ImplementationInstance as LicensingOptions;
        var product = builder.Configuration[$"{HubOptions.SectionName}:{nameof(HubOptions.ProductKey)}"] is { Length: > 0 } key ? key
            : licensing?.BaseProduct is { Length: > 0 } configured ? configured : HubSettings.DefaultProduct;
        if (licensing is not null && string.IsNullOrWhiteSpace(licensing.BaseProduct)) licensing.BaseProduct = product;
        services.AddDynasoftHubClient(builder.Configuration, hub => hub.ProductKey ??= product);
        services.AddDynasoftHubLicensing();
        services.AddDynasoftHubManagement();
        services.AddDynasoftHubWebhooks<HubWebhookHandler>();
        var connectionString = builder.Configuration.GetConnectionString(connectionStringName)
            ?? throw new InvalidOperationException($"Connection string '{connectionStringName}' is missing.");
        services.AddDynasoftHubEvents(events => events.UsePostgreSqlOutbox(connectionString));
        services.AddMemoryCache();

        services.AddSingleton<ILicenseChecker, HubLicenseChecker>();
        services.RemoveAll<DotFoundry.Licensing.IUsageEvents>();
        services.AddScoped<DotFoundry.Licensing.IUsageEvents, HubUsageEvents>();
        services.AddScoped<HubUsers>();
        services.AddSingleton<HubOrganizations>();
        services.AddSingleton<HubWebClient>();

        // Inicio de sesión de la web contra el Hub.
        services.AddSingleton<IConfigureOptions<OpenIdConnectOptions>, HubSignIn>();

        // Tokens del Hub en la API, además de los de los clientes M2M locales.
        services.AddAuthentication().AddJwtBearer(HubApiAuthentication.Scheme, _ => { });
        services.AddOptions<JwtBearerOptions>(HubApiAuthentication.Scheme)
            .Configure<IOptions<HubOptions>, HubConnection>((jwt, hub, connection) => HubApiAuthentication.Configure(jwt, hub.Value, connection, hub));
        services.Configure<AuthorizationOptions>(authorization => authorization.AddPolicy(SecurityDefaults.ApiPolicy, policy => policy
            .AddAuthenticationSchemes(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme, HubApiAuthentication.Scheme)
            .RequireAuthenticatedUser()
            .RequireAssertion(context => context.User.HasClaim(c => c.Type == SecurityDefaults.ClientIdClaim)
                || context.User.HasClaim(c => c.Type == LicensingClaims.Organization))));
        return builder;
    }

    /// <summary>Los avisos del Hub en <see cref="HubSettings.WebhooksPath"/>, solo en modo Hub.</summary>
    public static IEndpointRouteBuilder MapDotFoundryHub(this IEndpointRouteBuilder endpoints)
    {
        if (endpoints.ServiceProvider.GetService<HubSettings>() is { } settings)
            endpoints.MapHubWebhooks(settings.WebhooksPath);
        return endpoints;
    }
}
