using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Storage;
using DotFoundry.Security;

namespace DotFoundry.UI;

/// <summary>
/// La descarga de archivos del almacenamiento (<c>/{tenant}/{entorno}/files/{id}</c>, 15/10/2026): exige sesión, toma el
/// entorno de la dirección (o, sin prefijo, de la cookie) y la empresa de su cookie (como la raíz de la aplicación) y comprueba que quien pide pueda leer la tabla del archivo.
/// Con S3 redirige a un enlace firmado y temporal; con disco local (o S3 sin enlaces firmados) envía el contenido.
/// </summary>
public static class FileEndpoints
{
    public static IEndpointRouteBuilder MapDotFoundryFiles(this IEndpointRouteBuilder endpoints)
    {
        // Con el prefijo del entorno (el enlace de una página) y sin él (enlaces anteriores: entorno de la cookie).
        endpoints.MapGet("/{tenant}/{environment}" + FileStorage.DownloadPath + "/{id:guid}", DownloadAsync).RequireAuthorization();
        endpoints.MapGet(FileStorage.DownloadPath + "/{id:guid}", DownloadAsync).RequireAuthorization();
        // Lo que entrega una acción (ActionContext.Download): en memoria, una vez y para quien la ejecutó.
        endpoints.MapGet("/{tenant}/{environment}" + ActionDownloads.Path + "/{token}", ActionDownload).RequireAuthorization();
        return endpoints;
    }

    private static IResult ActionDownload(HttpContext http, string token, ActionDownloads downloads, DotFoundry.Extensions.ICurrentUser user)
    {
        if (downloads.Redeem(token, user.UserId) is not { } file) return Results.NotFound();
        http.Response.Headers.CacheControl = "no-store";
        // ?inline=1: para verlo en la página (la vista previa de un informe en PDF, 13/11/2026) en vez de descargarlo.
        if (http.Request.Query["inline"] == "1")
        {
            var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("inline");
            disposition.SetHttpFileName(file.Name);
            http.Response.Headers.ContentDisposition = disposition.ToString();
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.Bytes(file.Content, file.ContentType);
        }
        return Results.File(file.Content, file.ContentType, file.Name);
    }

    private static async Task<IResult> DownloadAsync(HttpContext http, Guid id, EnvironmentRegistry registry, EnvironmentAccessor session, CompanyService companies)
    {
        // El entorno de la dirección (/{tenant}/{entorno}/files/{id}, el enlace de una página); sin prefijo, el de la cookie.
        var runtime = EnvironmentAddress.FromRequest(http);
        if (runtime is null && http.Request.RouteValues.ContainsKey("tenant")) return Results.NotFound();
        runtime ??= registry.Find(http.Request.Cookies[SessionEndpoints.EnvironmentCookie]) ?? registry.Default;
        session.Use(runtime, company: null);
        var company = runtime.IsControlPlane ? null : await companies.ResolveAsync(http.Request.Cookies[SessionEndpoints.CompanyCookie], http.RequestAborted);
        session.Use(runtime, company);
        // FileStorage se resuelve después de fijar la sesión: su prefijo es el del entorno elegido.
        var files = http.RequestServices.GetRequiredService<FileStorage>();
        try
        {
            // ?inline=1 (13/11/2026): un PDF o una imagen se muestra en el navegador (el visor de la app); el resto, descarga.
            var inline = http.Request.Query["inline"] == "1";
            var download = await files.DownloadAsync(id, inline, http.RequestAborted);
            if (download is null) return Results.NotFound();
            http.Response.Headers.CacheControl = "private, max-age=300";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            if (download.Redirect is { } link) return Results.Redirect(link.ToString());
            var tag = new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{download.File.Sha256}\"");
            if (!download.Inline)
                return Results.Stream(download.Content!, download.File.ContentType, download.File.FileName, lastModified: download.File.CreatedAt, entityTag: tag);
            // Solo la propia aplicación puede enmarcarlo (el visor de PDF va en un iframe).
            http.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'self'";
            http.Response.Headers.ContentDisposition = S3BlobStore.ContentDisposition(download.File.FileName, inline: true);
            return Results.Stream(download.Content!, download.File.ContentType, lastModified: download.File.CreatedAt, entityTag: tag, enableRangeProcessing: true);
        }
        catch (PermissionDeniedException)
        {
            return Results.Forbid();
        }
    }
}
