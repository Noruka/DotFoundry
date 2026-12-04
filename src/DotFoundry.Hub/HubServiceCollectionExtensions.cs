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
    /// Connects the platform to Dynasoft Hub if <c>DotFoundry:Identity:Mode</c> is <c>Hub</c>; otherwise it does
    /// nothing and everything stays local. Call it after <c>AddDotFoundrySecurity</c>. Registers the licensor (environment
    /// heartbeat), sign-in against the Hub with shadow users, Hub tokens in the API, webhooks and
    /// usage events with their PostgreSQL queue. The minimum configuration is the one in the Hub guide:
    /// <c>Hub:ProductKey</c>, the <c>Hub:Credential</c> credential and the secrets; if the Hub does not answer, the host still starts.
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

        // The base product is Hub:ProductKey; without it, DotFoundry:Licensing:BaseProduct or "dotfoundry".
        // No Hub URLs, authority or project: the SDK looks them up through Discovery on first use.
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

        // Web sign-in against the Hub.
        services.AddSingleton<IConfigureOptions<OpenIdConnectOptions>, HubSignIn>();

        // Hub tokens in the API, in addition to those of local M2M clients.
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

    /// <summary>The Hub webhooks at <see cref="HubSettings.WebhooksPath"/>, only in Hub mode.</summary>
    public static IEndpointRouteBuilder MapDotFoundryHub(this IEndpointRouteBuilder endpoints)
    {
        if (endpoints.ServiceProvider.GetService<HubSettings>() is { } settings)
            endpoints.MapHubWebhooks(settings.WebhooksPath);
        return endpoints;
    }
}
