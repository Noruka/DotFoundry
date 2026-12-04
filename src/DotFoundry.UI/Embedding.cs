using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.UI.Services;

namespace DotFoundry.UI;

/// <summary>
/// Headers for embedded pages (<c>/{tenant}/{environment}/embed/{page}</c>): only the application itself and the origins
/// in <c>DotFoundry:Embedding:AllowedOrigins</c> can put them in an iframe (<c>frame-ancestors</c>; the
/// <c>X-Frame-Options</c> set by antiforgery protection is removed), the token in the URL does not leak through
/// <c>Referer</c>, and the response is not cached.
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
