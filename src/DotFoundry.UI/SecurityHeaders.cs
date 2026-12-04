using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace DotFoundry.UI;

/// <summary>
/// Security headers on every app response:
/// <list type="bullet">
/// <item><c>Content-Security-Policy</c>: scripts only from the app's own files (nothing inline or from other origins),
/// own and inline styles (components set them in attributes), own images and fonts, <c>data:</c> and <c>blob:</c>,
/// same-origin connections (the circuit), own frames (the PDF preview), and no one may put the app in an iframe except
/// the app itself; embedded pages and files set their own <c>frame-ancestors</c>.</item>
/// <item><c>Referrer-Policy: strict-origin-when-cross-origin</c>, <c>X-Content-Type-Options: nosniff</c> and a
/// <c>Permissions-Policy</c> that turns off camera, microphone, geolocation and payment.</item>
/// </list>
/// The Hangfire dashboard (<c>/jobs</c>) ships its own inline scripts and is left without a script policy.
/// </summary>
public static class SecurityHeaders
{
    public const string Policy = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; "
        + "font-src 'self' data:; connect-src 'self'; frame-src 'self' blob:; object-src 'none'; base-uri 'self'; form-action 'self'";

    /// <summary>Runs first, so its headers are written last and see what the others set.</summary>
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
            // frame-ancestors: the one set by an embedded page or a file download, or only the app itself.
            var existing = headers.ContentSecurityPolicy.ToString();
            var ancestors = existing.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(d => d.StartsWith("frame-ancestors", StringComparison.OrdinalIgnoreCase)) ?? "frame-ancestors 'self'";
            headers.ContentSecurityPolicy = $"{Policy}; {ancestors}";
            return Task.CompletedTask;
        });
        await next(http);
    });
}
