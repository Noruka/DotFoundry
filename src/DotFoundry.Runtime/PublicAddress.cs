using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DotFoundry.Runtime;

/// <summary>
/// The instance's public address and the proxy in front of it.
/// <list type="bullet">
/// <item><c>DotFoundry:PublicUrl</c> (<c>https://erp.example.com</c>): when set, every request is treated as arriving at
/// that address regardless of the <c>Host</c> header, so the token issuer, API links and sign-in redirects cannot be
/// spoofed. When unset (development), the request's own address is used.</item>
/// <item><c>DotFoundry:Proxy:KnownNetworks</c> (CIDR list): who <c>X-Forwarded-For/Proto</c> are accepted from. By
/// default the machine itself and private networks (the Docker or Coolify proxy), never the internet; in production the
/// server log warns (<c>DF0636</c>) until it names the proxy's own network, because anything else on a private network
/// could otherwise pose as any client address.</item>
/// </list>
/// </summary>
public static class PublicAddress
{
    public const string Section = "DotFoundry:PublicUrl";

    /// <summary>The networks forwarded headers are accepted from without any configuration.</summary>
    public static readonly string[] DefaultProxyNetworks = ["127.0.0.0/8", "::1/128", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7"];

    /// <summary>The configured public address, or null.</summary>
    public static Uri? From(IConfiguration configuration)
    {
        var text = configuration[Section];
        if (string.IsNullOrWhiteSpace(text))
            return null;
        if (!Uri.TryCreate(text.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || uri.Query.Length > 0)
            throw new InvalidOperationException($"DotFoundry:PublicUrl must be an absolute http(s) address like https://erp.example.com, not '{text}'. (DF0393)");
        return uri;
    }

    /// <summary>Registers the public address and which proxies are trusted.</summary>
    public static IHostApplicationBuilder AddDotFoundryPublicAddress(this IHostApplicationBuilder builder)
    {
        var publicUrl = From(builder.Configuration);
        var configured = builder.Configuration.GetSection("DotFoundry:Proxy:KnownNetworks").Get<string[]>() is { Length: > 0 } list ? list : null;
        builder.Services.AddSingleton(new PublicAddressOptions(publicUrl) { DefaultProxyNetworks = configured is null });
        var networks = configured ?? DefaultProxyNetworks;
        // Runs after ASPNETCORE_FORWARDEDHEADERS_ENABLED, which clears the lists and trusts anyone.
        builder.Services.PostConfigure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            foreach (var network in networks)
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network.Trim()));
        });
        return builder;
    }

    /// <summary>
    /// First in the pipeline: with <c>PublicUrl</c>, the request's scheme, host and path base are the public ones. It goes
    /// before anything that builds addresses (security, API, environments).
    /// </summary>
    public static IApplicationBuilder UseDotFoundryPublicAddress(this IApplicationBuilder app)
    {
        var options = app.ApplicationServices.GetService<PublicAddressOptions>();
        if (options is { DefaultProxyNetworks: true } && app.ApplicationServices.GetService<IHostEnvironment>()?.IsProduction() == true)
            app.ApplicationServices.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger(typeof(PublicAddress).FullName!)
                .LogWarning("Forwarded headers are accepted from every private network. Set DotFoundry:Proxy:KnownNetworks to the network of the reverse proxy. ({Code})",
                    Security.SecurityHardeningErrors.DefaultProxyNetworks);
        if (options?.Url is not { } url)
            return app;
        var host = new HostString(url.IsDefaultPort ? url.Host : $"{url.Host}:{url.Port}");
        var pathBase = new PathString(url.AbsolutePath.TrimEnd('/'));
        return app.Use((http, next) =>
        {
            http.Request.Scheme = url.Scheme;
            http.Request.Host = host;
            if (pathBase.HasValue && http.Request.Path.StartsWithSegments(pathBase, out var rest))
            {
                http.Request.PathBase = pathBase;
                http.Request.Path = rest;
            }
            return next(http);
        });
    }
}

/// <summary>The public address (<see cref="PublicAddress"/>); null when not configured.</summary>
public sealed record PublicAddressOptions(Uri? Url)
{
    /// <summary>Whether forwarded headers are trusted from every private network because no proxy network is configured.</summary>
    public bool DefaultProxyNetworks { get; init; }
}
