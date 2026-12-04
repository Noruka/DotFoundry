using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace DotFoundry.UI;

/// <summary>
/// Cabeceras de seguridad de toda respuesta de la aplicación (03/12/2026, auditoría S-09):
/// <list type="bullet">
/// <item><c>Content-Security-Policy</c>: scripts solo de archivos de la propia aplicación (nada en línea ni de otros
/// orígenes), estilos propios y en línea (los componentes los ponen en atributos), imágenes y fuentes propias, <c>data:</c> y
/// <c>blob:</c>, conexiones al mismo origen (el circuito), marcos propios (la vista previa de PDF) y nadie puede meter la
/// aplicación en un iframe salvo la propia aplicación; las páginas incrustadas y los archivos ponen su <c>frame-ancestors</c>.</item>
/// <item><c>Referrer-Policy: strict-origin-when-cross-origin</c>, <c>X-Content-Type-Options: nosniff</c> y un
/// <c>Permissions-Policy</c> que apaga cámara, micrófono, geolocalización y pagos.</item>
/// </list>
/// El panel de Hangfire (<c>/jobs</c>) trae sus propios scripts en línea y se deja sin política de scripts.
/// </summary>
public static class SecurityHeaders
{
    public const string Policy = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; "
        + "font-src 'self' data:; connect-src 'self'; frame-src 'self' blob:; object-src 'none'; base-uri 'self'; form-action 'self'";

    /// <summary>Va el primero, para que sus cabeceras se escriban las últimas y vean lo que pusieron los demás.</summary>
    public static IApplicationBuilder UseDotFoundrySecurityHeaders(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        http.Response.OnStarting(() =>
        {
            var headers = http.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            if (!headers.ContainsKey("Referrer-Policy")) headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";
            if (http.Request.Path.StartsWithSegments("/jobs"))
                return Task.CompletedTask;
            // frame-ancestors: el que puso una página incrustada o la descarga de un archivo, o solo la propia aplicación.
            var existing = headers.ContentSecurityPolicy.ToString();
            var ancestors = existing.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(d => d.StartsWith("frame-ancestors", StringComparison.OrdinalIgnoreCase)) ?? "frame-ancestors 'self'";
            headers.ContentSecurityPolicy = $"{Policy}; {ancestors}";
            return Task.CompletedTask;
        });
        await next(http);
    });
}
