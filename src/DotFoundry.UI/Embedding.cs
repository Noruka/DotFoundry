using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.UI.Services;

namespace DotFoundry.UI;

/// <summary>
/// Cabeceras de las páginas incrustadas (13/11/2026, <c>/{tenant}/{entorno}/embed/{página}</c>): solo las pueden meter en un
/// iframe la propia aplicación y los orígenes de <c>DotFoundry:Embedding:AllowedOrigins</c> (<c>frame-ancestors</c>; se quita el
/// <c>X-Frame-Options</c> que pone la protección antifalsificación), el token de la dirección no sale en el
/// <c>Referer</c> y la respuesta no se guarda en caché.
/// </summary>
public static class Embedding
{
    public static IApplicationBuilder UseDotFoundryEmbedding(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        var segments = (http.Request.Path.Value ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length >= 4 && segments[2] == "embed")
        {
            var origins = EmbedLinks.AllowedOrigins(http.RequestServices.GetRequiredService<IConfiguration>());
            http.Response.OnStarting(() =>
            {
                var headers = http.Response.Headers;
                headers.Remove("X-Frame-Options");
                headers.ContentSecurityPolicy = $"frame-ancestors {string.Join(' ', ["'self'", .. origins])}";
                headers["Referrer-Policy"] = "no-referrer";
                headers.CacheControl = "no-store";
                return Task.CompletedTask;
            });
        }
        await next(http);
    });
}
