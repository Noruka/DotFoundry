using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DotFoundry.Runtime;

/// <summary>
/// La dirección pública de la instancia y el proxy delante de ella (03/12/2026, auditoría S-05).
/// <list type="bullet">
/// <item><c>DotFoundry:PublicUrl</c> (<c>https://erp.example.com</c>): con ella, toda petición se trata como llegada a esa
/// dirección, diga lo que diga la cabecera <c>Host</c>; el emisor de los tokens, los enlaces de la API y las vueltas del
/// inicio de sesión no se pueden falsear. Sin ella (desarrollo), la de la petición.</item>
/// <item><c>DotFoundry:Proxy:KnownNetworks</c> (lista CIDR): de quién se aceptan <c>X-Forwarded-For/Proto</c>. Por
/// defecto, la propia máquina y las redes privadas (el proxy de Docker o de Coolify), nunca internet.</item>
/// </list>
/// </summary>
public static class PublicAddress
{
    public const string Section = "DotFoundry:PublicUrl";

    /// <summary>Las redes de las que se aceptan cabeceras reenviadas sin configurar nada.</summary>
    public static readonly string[] DefaultProxyNetworks = ["127.0.0.0/8", "::1/128", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7"];

    /// <summary>La dirección pública configurada, o null.</summary>
    public static Uri? From(IConfiguration configuration)
    {
        var text = configuration[Section];
        if (string.IsNullOrWhiteSpace(text))
            return null;
        if (!Uri.TryCreate(text.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || uri.Query.Length > 0)
            throw new InvalidOperationException($"DotFoundry:PublicUrl must be an absolute http(s) address like https://erp.example.com, not '{text}'. (DF0393)");
        return uri;
    }

    /// <summary>Registra la dirección pública y en qué proxies se confía.</summary>
    public static IHostApplicationBuilder AddDotFoundryPublicAddress(this IHostApplicationBuilder builder)
    {
        var publicUrl = From(builder.Configuration);
        builder.Services.AddSingleton(new PublicAddressOptions(publicUrl));
        var networks = builder.Configuration.GetSection("DotFoundry:Proxy:KnownNetworks").Get<string[]>() is { Length: > 0 } configured ? configured : DefaultProxyNetworks;
        // Después de ASPNETCORE_FORWARDEDHEADERS_ENABLED, que vacía las listas y confía en cualquiera.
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
    /// Primero del pipeline: con <c>PublicUrl</c>, el esquema, el host y la base de la petición son los públicos. Va antes
    /// que todo lo que construye direcciones (seguridad, API, entornos).
    /// </summary>
    public static IApplicationBuilder UseDotFoundryPublicAddress(this IApplicationBuilder app)
    {
        var options = app.ApplicationServices.GetService<PublicAddressOptions>();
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

/// <summary>La dirección pública (<see cref="PublicAddress"/>); null sin configurar.</summary>
public sealed record PublicAddressOptions(Uri? Url);
