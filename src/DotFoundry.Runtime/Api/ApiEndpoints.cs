using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using DotFoundry.Runtime.Api.Webhooks;

namespace DotFoundry.Runtime.Api;

/// <summary>
/// Las direcciones de las API OData: <c>/{tenant}/{entorno}/api/{publisher}/{group}/{version}/…</c> (también su <c>$batch</c>)
/// y las suscripciones a cambios, <c>/{tenant}/{entorno}/api/v1.0/subscriptions</c>. El host exige el token de un cliente
/// M2M con <c>RequireAuthorization(SecurityDefaults.ApiPolicy)</c> sobre el grupo que devuelve.
/// </summary>
public static class ApiEndpoints
{
    public const string Pattern = "/{tenant}/{environment}/api/{publisher}/{group}/{version}/{**path}";
    public const string SubscriptionsPattern = "/{tenant}/{environment}/api/" + SubscriptionService.Version + "/{resource}";

    /// <summary>La política de límite de peticiones de la API.</summary>
    public const string RatePolicy = "dotfoundry-api";

    /// <summary>
    /// Límite de peticiones por cliente de la API (hallazgo 13 del informe de solidez, 03/12/2026): una ventana de un minuto
    /// por cliente (su <c>client_id</c>; sin token, la dirección IP) con <c>DotFoundry:Api:RequestsPerMinute</c> peticiones
    /// (600 por defecto). Al pasarse, 429 con <c>Retry-After</c> y <c>DF0387</c>. Un <c>$batch</c> cuenta como una.
    /// </summary>
    public static IServiceCollection AddDotFoundryApiRateLimit(this IServiceCollection services, IConfiguration configuration)
    {
        var perMinute = configuration.GetValue("DotFoundry:Api:RequestsPerMinute", 600);
        services.AddRateLimiter(options =>
        {
            options.AddPolicy(RatePolicy, http => RateLimitPartition.GetFixedWindowLimiter(
                http.User.FindFirst(ApiService.ClientIdClaim)?.Value is { } client ? "client:" + client : "ip:" + http.Connection.RemoteIpAddress,
                _ => new FixedWindowRateLimiterOptions { PermitLimit = Math.Max(1, perMinute), Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            var previous = options.OnRejected;
            options.OnRejected = async (context, cancellationToken) =>
            {
                if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName != RatePolicy)
                {
                    if (previous is not null) await previous(context, cancellationToken);
                    return;
                }
                var http = context.HttpContext;
                http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry))
                    http.Response.Headers.RetryAfter = ((int)Math.Ceiling(retry.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                await http.Response.WriteAsJsonAsync(new { error = new { code = HardeningErrors.RateLimited, message = $"Too many requests from this API client; try again later. ({HardeningErrors.RateLimited})" } }, cancellationToken);
            };
        });
        return services;
    }

    public static RouteGroupBuilder MapDotFoundryApi(this IEndpointRouteBuilder endpoints)
    {
        var routes = endpoints.MapGroup(string.Empty);
        routes.RequireRateLimiting(RatePolicy);
        routes.MapMethods(Pattern, [HttpMethods.Get, HttpMethods.Post, HttpMethods.Patch, HttpMethods.Delete],
                (HttpContext http, string tenant, string environment, string publisher, string group, string version, string? path, ApiService api)
                    => api.HandleAsync(http, tenant, environment, publisher, group, version, path))
            .DisableAntiforgery();
        // Dos tramos tras «api» no casan con el patrón de arriba (que pide publicador, grupo y versión).
        routes.MapMethods(SubscriptionsPattern, [HttpMethods.Get, HttpMethods.Post, HttpMethods.Patch, HttpMethods.Delete],
                (HttpContext http, string tenant, string environment, string resource, SubscriptionService subscriptions)
                    => subscriptions.HandleAsync(http, tenant, environment, resource))
            .DisableAntiforgery();
        return routes;
    }
}
