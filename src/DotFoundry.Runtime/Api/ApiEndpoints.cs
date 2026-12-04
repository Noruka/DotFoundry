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
/// The OData API addresses: <c>/{tenant}/{environment}/api/{publisher}/{group}/{version}/…</c> (including its
/// <c>$batch</c>) and change subscriptions, <c>/{tenant}/{environment}/api/v1.0/subscriptions</c>. The host requires an
/// M2M client token with <c>RequireAuthorization(SecurityDefaults.ApiPolicy)</c> on the returned group.
/// </summary>
public static class ApiEndpoints
{
    public const string Pattern = "/{tenant}/{environment}/api/{publisher}/{group}/{version}/{**path}";
    public const string SubscriptionsPattern = "/{tenant}/{environment}/api/" + SubscriptionService.Version + "/{resource}";

    /// <summary>The API rate limiting policy.</summary>
    public const string RatePolicy = "dotfoundry-api";

    /// <summary>
    /// Rate limit per API client: a one-minute window per client (its <c>client_id</c>; without a token, the IP address)
    /// with <c>DotFoundry:Api:RequestsPerMinute</c> requests (600 by default). Beyond that, 429 with <c>Retry-After</c> and
    /// <c>DF0387</c>. A <c>$batch</c> counts as one.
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
        // Two segments after "api" do not match the pattern above (which needs publisher, group and version).
        routes.MapMethods(SubscriptionsPattern, [HttpMethods.Get, HttpMethods.Post, HttpMethods.Patch, HttpMethods.Delete],
                (HttpContext http, string tenant, string environment, string resource, SubscriptionService subscriptions)
                    => subscriptions.HandleAsync(http, tenant, environment, resource))
            .DisableAntiforgery();
        return routes;
    }
}
