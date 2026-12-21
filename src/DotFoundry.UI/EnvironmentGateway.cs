using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Threading.RateLimiting;
using DotFoundry.ControlPlane;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Hosting;
using DotFoundry.Runtime.Quotas;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.Transforms;
using Yarp.ReverseProxy.Transforms.Builder;

namespace DotFoundry.UI;

/// <summary>
/// The main instance in front of the environments: a request to <c>/{tenant}/{environment}/…</c> of an environment that
/// runs in its own container is forwarded to that container (starting it first if it is asleep), with its circuit,
/// WebSockets and files; everything else goes on to this instance. With quotas on, it also limits each environment's
/// requests per minute to its plan's.
/// </summary>
public static class EnvironmentGateway
{
    /// <summary>Segments after the prefix that are not counted against the request quota: the circuit and static assets.</summary>
    private static readonly string[] Unmetered = ["_blazor", "_framework", "_content"];

    /// <summary>Registers the forwarder the gateway uses.</summary>
    public static IServiceCollection AddDotFoundryEnvironmentGateway(this IServiceCollection services)
    {
        services.AddHttpForwarder();
        return services;
    }

    /// <summary>
    /// Before <see cref="EnvironmentAddress.UseDotFoundryEnvironmentAddress"/>: forwards container environments and applies
    /// the request quota. Nothing to do in an environment's own container, nor without containers and quotas.
    /// </summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("browser")]
    public static IApplicationBuilder UseDotFoundryEnvironmentGateway(this IApplicationBuilder app)
    {
        var services = app.ApplicationServices;
        var hosting = services.GetService<HostingOptions>() ?? new HostingOptions();
        var quotas = services.GetService<QuotaState>();
        var containers = services.GetService<ContainerEnvironments>();
        if (hosting.IsWorker || (containers is null && quotas?.Enabled != true))
            return app;
        var registry = services.GetRequiredService<EnvironmentRegistry>();
        var forwarder = services.GetRequiredService<IHttpForwarder>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(EnvironmentGateway));
        var limits = new RequestLimits();
        var invoker = new HttpMessageInvoker(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false,
            EnableMultipleHttp2Connections = true,
            ActivityHeadersPropagator = new ReverseProxyPropagator(DistributedContextPropagator.Current),
            ConnectTimeout = TimeSpan.FromSeconds(15),
        });
        // X-Forwarded-For/Proto/Host for the container, which trusts private networks, and the path base the public
        // address may add.
        var transformer = services.GetRequiredService<ITransformBuilder>().Create(context =>
        {
            context.AddOriginalHost(true);
            context.AddRequestTransform(transform =>
            {
                transform.Path = transform.HttpContext.Request.PathBase.Add(transform.Path);
                return ValueTask.CompletedTask;
            });
        });

        return app.Use(async (http, next) =>
        {
            var segments = (http.Request.Path.Value ?? string.Empty).Split('/', 4);
            if (segments.Length < 3 || segments[1].Length == 0 || segments[2].Length == 0
                || string.Equals(segments[1], AdminCenter.PathSegment, StringComparison.OrdinalIgnoreCase)
                || registry.Describe(Uri.UnescapeDataString(segments[2])) is not { IsControlPlane: false } environment
                || !string.Equals(environment.CustomerCode, Uri.UnescapeDataString(segments[1]), StringComparison.OrdinalIgnoreCase))
            {
                await next(http);
                return;
            }
            var first = segments.Length > 3 ? segments[3].Split('/', 2)[0] : string.Empty;
            if (quotas?.PlanOf(environment.CustomerCode) is { RequestsPerMinute: > 0 } plan && !Unmetered.Contains(first, StringComparer.Ordinal)
                && !limits.TryAcquire(environment.Name, plan.RequestsPerMinute))
            {
                http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                http.Response.Headers.RetryAfter = "60";
                await http.Response.WriteAsync($"Too many requests to environment {environment.Name} for its plan; try again in a minute. ({QuotaErrors.RateLimited})");
                return;
            }
            // The browser sign-in's one-time code lives in this instance, where the approval screen ran: it is redeemed here.
            var redeemsDeveloperCode = HttpMethods.IsPost(http.Request.Method) && segments.Length > 3
                && string.Equals(segments[3].TrimEnd('/'), DotFoundry.Runtime.Extensions.Development.DeveloperPublishEndpoints.Segment + "/token", StringComparison.OrdinalIgnoreCase);
            if (environment is not RemoteEnvironment { Hosting: EnvironmentHosting.Container } remote || containers is null || redeemsDeveloperCode)
            {
                await next(http);
                return;
            }
            ContainerEnvironments.Lease lease;
            try
            {
                lease = await containers.AcquireAsync(remote, http.RequestAborted);
            }
            catch (Exception ex) when (ex is TimeoutException or ContainerHostingException or HttpRequestException)
            {
                logger.LogWarning(ex, "Environment {Environment} could not be started for a request.", remote.Name);
                http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                http.Response.Headers.RetryAfter = "10";
                await http.Response.WriteAsync($"Environment {remote.Name} is starting; try again in a few seconds. ({HostingErrors.NotReady})");
                return;
            }
            using (lease)
            {
                var error = await forwarder.SendAsync(http, lease.Address.ToString(), invoker, ForwarderRequestConfig.Empty, transformer);
                if (error != ForwarderError.None && error != ForwarderError.RequestCanceled)
                {
                    logger.LogWarning(http.Features.Get<IForwarderErrorFeature>()?.Exception, "Forwarding to environment {Environment} failed: {Error}.", remote.Name, error);
                    // The container may have stopped on its own: the next request starts it again.
                    if (error is ForwarderError.Request or ForwarderError.RequestTimedOut)
                        containers.Observe(remote.Name, ContainerState.Stopped);
                }
            }
        });
    }

    /// <summary>One fixed one-minute window per environment, recreated when its plan's limit changes.</summary>
    private sealed class RequestLimits
    {
        private readonly ConcurrentDictionary<string, (int Limit, FixedWindowRateLimiter Limiter)> _limiters = new(StringComparer.OrdinalIgnoreCase);

        public bool TryAcquire(string environment, int perMinute)
        {
            var entry = _limiters.AddOrUpdate(environment,
                _ => (perMinute, Create(perMinute)),
                (_, current) => current.Limit == perMinute ? current : (perMinute, Create(perMinute)));
            using var lease = entry.Limiter.AttemptAcquire();
            return lease.IsAcquired;
        }

        private static FixedWindowRateLimiter Create(int perMinute) => new(new FixedWindowRateLimiterOptions
        {
            PermitLimit = perMinute,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true,
        });
    }
}
