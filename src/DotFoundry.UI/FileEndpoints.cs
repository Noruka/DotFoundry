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
/// Downloads files from storage (<c>/{tenant}/{environment}/files/{id}</c>). Requires a session, takes the environment
/// from the address (or, without a prefix, from the cookie) and the company from its cookie, and checks that the caller
/// can read the file's table. With S3 it redirects to a signed, temporary link; with local disk (or S3 without signed
/// links) it sends the content. Only a previewable file (<see cref="FilePreviews"/>) is sent with its own content type;
/// anything else goes as <c>application/octet-stream</c> in a sandbox, so an uploaded script or page never runs or
/// loads on the instance's origin.
/// </summary>
public static class FileEndpoints
{
    /// <summary>What every downloaded file carries: other sites cannot embed it, and a non-previewable one cannot run.</summary>
    private static void Harden(HttpResponse response, bool inline)
    {
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        // Only the app itself may frame a preview (the PDF viewer is an iframe).
        response.Headers.ContentSecurityPolicy = inline ? "frame-ancestors 'self'" : "sandbox; default-src 'none'";
    }

    private const string Opaque = "application/octet-stream";

    public static IEndpointRouteBuilder MapDotFoundryFiles(this IEndpointRouteBuilder endpoints)
    {
        // With the environment prefix (a page link) and without it (older links: environment from the cookie).
        endpoints.MapGet("/{tenant}/{environment}" + FileStorage.DownloadPath + "/{id:guid}", DownloadAsync).RequireAuthorization();
        endpoints.MapGet(FileStorage.DownloadPath + "/{id:guid}", DownloadAsync).RequireAuthorization();
        // A file produced by an action (ActionContext.Download): in memory, once, and only for the user who ran it.
        endpoints.MapGet("/{tenant}/{environment}" + ActionDownloads.Path + "/{token}", ActionDownload).RequireAuthorization();
        return endpoints;
    }

    private static IResult ActionDownload(HttpContext http, string token, ActionDownloads downloads, DotFoundry.Extensions.ICurrentUser user)
    {
        if (downloads.Redeem(token, user.UserId) is not { } file) return Results.NotFound();
        http.Response.Headers.CacheControl = "no-store";
        // ?inline=1: show it in the page (e.g. a PDF report preview) instead of downloading it.
        var inline = http.Request.Query["inline"] == "1" && FilePreviews.CanPreview(file.ContentType);
        Harden(http.Response, inline);
        if (inline)
        {
            var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("inline");
            disposition.SetHttpFileName(file.Name);
            http.Response.Headers.ContentDisposition = disposition.ToString();
            return Results.Bytes(file.Content, file.ContentType);
        }
        return Results.File(file.Content, Opaque, file.Name);
    }

    private static async Task<IResult> DownloadAsync(HttpContext http, Guid id, EnvironmentRegistry registry, EnvironmentAccessor session, CompanyService companies)
    {
        // The environment from the address (/{tenant}/{environment}/files/{id}); without a prefix, from the cookie.
        var runtime = EnvironmentAddress.FromRequest(http);
        if (runtime is null && http.Request.RouteValues.ContainsKey("tenant")) return Results.NotFound();
        runtime ??= registry.Find(http.Request.Cookies[SessionEndpoints.EnvironmentCookie]) ?? registry.Default;
        session.Use(runtime, company: null);
        var company = runtime.IsControlPlane ? null : await companies.ResolveAsync(http.Request.Cookies[SessionEndpoints.CompanyCookie], http.RequestAborted);
        session.Use(runtime, company);
        // FileStorage is resolved after the session is set: its prefix is the selected environment's.
        var files = http.RequestServices.GetRequiredService<FileStorage>();
        try
        {
            // ?inline=1: a PDF or an image is shown in the browser (the app's viewer); anything else is downloaded.
            var inline = http.Request.Query["inline"] == "1";
            var download = await files.DownloadAsync(id, inline, http.RequestAborted);
            if (download is null) return Results.NotFound();
            http.Response.Headers.CacheControl = "private, max-age=300";
            if (download.Redirect is { } link) return Results.Redirect(link.ToString());
            Harden(http.Response, download.Inline);
            var tag = new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{download.File.Sha256}\"");
            if (!download.Inline)
                return Results.Stream(download.Content!, Opaque, download.File.FileName, lastModified: download.File.CreatedAt, entityTag: tag);
            http.Response.Headers.ContentDisposition = S3BlobStore.ContentDisposition(download.File.FileName, inline: true);
            return Results.Stream(download.Content!, download.File.ContentType, lastModified: download.File.CreatedAt, entityTag: tag, enableRangeProcessing: true);
        }
        catch (PermissionDeniedException)
        {
            return Results.Forbid();
        }
    }
}
