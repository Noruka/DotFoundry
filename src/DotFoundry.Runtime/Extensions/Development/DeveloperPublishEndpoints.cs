using DotFoundry.Runtime.Api;
using DotFoundry.Runtime.Debugging;
using DotFoundry.Security;
using DotFoundry.Tables;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DotFoundry.Runtime.Extensions.Development;

/// <summary>
/// What <c>dotnet dotfoundry publish</c> calls, under <c>/{tenant}/{environment}/_dev</c> of a sandbox:
/// <list type="bullet">
/// <item><c>POST packages</c> with the <c>.nupkg</c> as the body: stores it like an upload from the Extensions page and
/// installs it as soon as validation accepts it (202 with the package).</item>
/// <item><c>GET packages/{id}</c>: its status and validation report, until it is installed or rejected.</item>
/// <item><c>POST debug</c>: opens a live debug session on the caller's next browser session and returns what a debugger
/// needs to attach.</item>
/// <item><c>POST token</c> (no token needed): exchanges the one-time code of the browser sign-in and its PKCE verifier
/// for a developer token. <c>DELETE token</c> revokes the token that calls it.</item>
/// </list>
/// The host requires a developer token (<see cref="DeveloperTokens"/>) on the returned group; the caller then acts as the
/// token's owner, so uploading still needs a super administrator (<c>DF0120</c>). Outside a sandbox: <c>DF0520</c>.
/// </summary>
public static class DeveloperPublishEndpoints
{
    public const string Segment = "_dev";
    public const string Pattern = "/{tenant}/{environment}/" + Segment;

    /// <summary>The source recorded on packages published this way (the Extensions page shows it).</summary>
    public const string Source = "developer";

    public static RouteGroupBuilder MapDotFoundryDeveloperPublish(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(Pattern);
        group.MapPost("/packages", (HttpContext http, string tenant, string environment) => RunAsync(http, tenant, environment, PublishAsync));
        group.MapGet("/packages/{id:guid}", (HttpContext http, string tenant, string environment, Guid id) => RunAsync(http, tenant, environment, async context =>
        {
            var package = (await context.RequestServices.GetRequiredService<ExtensionPackageService>().ListAsync(context.RequestAborted)).FirstOrDefault(p => p.SystemId == id);
            return package is null ? Error(StatusCodes.Status404NotFound, "NotFound", $"There is no package {id} in this environment.") : Results.Json(Describe(package));
        }));
        group.MapPost("/debug", (HttpContext http, string tenant, string environment, DeveloperDebugRequest? request) => RunAsync(http, tenant, environment, async context =>
        {
            var debug = context.RequestServices.GetRequiredService<DebugSessionService>();
            var session = await debug.OpenNextSessionAsync(new DebugNextSessionOptions
            {
                Description = "dotnet dotfoundry publish --debug",
                Live = true,
                Minutes = Math.Clamp(request?.Minutes ?? 30, 1, 30),
            }, context.RequestAborted);
            var (name, token) = debug.Attach(session);
            return Results.Json(new { session = session.SystemId, environment = name, token, expiresAt = session.ExpiresAt });
        }));
        group.MapPost("/token", ExchangeAsync).AllowAnonymous();
        group.MapDelete("/token", (HttpContext http, string tenant, string environment) => RunAsync(http, tenant, environment, async context =>
        {
            var id = Guid.Parse(context.User.FindFirst(DeveloperTokens.TokenClaim)!.Value);
            await context.RequestServices.GetRequiredService<DeveloperTokens>().DeleteAsync(id, context.RequestAborted);
            return Results.NoContent();
        }));
        // Anything else under the segment is a real 404, not the pages' catch-all route.
        group.Map("/{**rest}", () => Results.NotFound());
        return group;
    }

    private static async Task<IResult> ExchangeAsync(HttpContext http, string tenant, string environment, DeveloperTokenRequest? request)
    {
        var tokens = http.RequestServices.GetRequiredService<DeveloperTokens>();
        var runtime = http.RequestServices.GetRequiredService<Environments.EnvironmentRegistry>().Describe(environment);
        if (request is null || runtime is null || !string.Equals(runtime.CustomerCode, tenant, StringComparison.OrdinalIgnoreCase))
            return Error(StatusCodes.Status400BadRequest, DeveloperPublishErrors.TokenRejected, $"The sign-in code is not valid for {tenant}/{environment}. ({DeveloperPublishErrors.TokenRejected})");
        var issued = await tokens.RedeemAsync(request.Code, request.CodeVerifier, request.RedirectUri, runtime.Name, request.Description, request.PublicKey, http.RequestAborted);
        if (issued is not { } created)
            return Error(StatusCodes.Status400BadRequest, DeveloperPublishErrors.TokenRejected,
                $"The sign-in code is unknown, expired, already used or does not match this request: sign in again. ({DeveloperPublishErrors.TokenRejected})");
        return Results.Json(new { token = created.Token, expiresAt = created.Row.ExpiresAt });
    }

    private static async Task<IResult> PublishAsync(HttpContext http)
    {
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = ExtensionPackageService.MaxPackageSize + 1;
        using var buffer = new MemoryStream();
        try
        {
            await http.Request.Body.CopyToAsync(buffer, http.RequestAborted);
        }
        catch (BadHttpRequestException)
        {
            return Error(StatusCodes.Status413PayloadTooLarge, "TooLarge", $"The package exceeds {ExtensionPackageService.MaxPackageSize / 1024 / 1024} MB.");
        }
        var bytes = buffer.ToArray();
        var id = ExtensionPackageReader.Read(bytes).Manifest.Id;
        var packages = http.RequestServices.GetRequiredService<ExtensionPackageService>();
        await packages.RequireAdministratorAsync(http.RequestAborted);
        // Earlier publishes of this extension that are not installed only mattered for their report.
        foreach (var old in (await packages.ListAsync(http.RequestAborted))
                     .Where(p => p.Source == Source && p.Status != PackageStatus.Installed && string.Equals(p.ExtensionId, id, StringComparison.OrdinalIgnoreCase)))
            await packages.DeleteAsync(old.SystemId, http.RequestAborted);
        var name = http.Request.Query["file"].ToString() is { Length: > 0 } file ? file : $"{id}.nupkg";
        var package = await packages.UploadAsync(name, new MemoryStream(bytes), http.RequestAborted, Source, autoInstall: true);
        return Results.Json(Describe(package), statusCode: StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> RunAsync(HttpContext http, string tenant, string environment, Func<HttpContext, Task<IResult>> handle)
    {
        if (!http.User.HasClaim(c => c.Type == DeveloperTokens.TokenClaim))
            return Error(StatusCodes.Status401Unauthorized, DeveloperPublishErrors.TokenRejected, $"Send a developer token in the Authorization header. ({DeveloperPublishErrors.TokenRejected})");
        try
        {
            var runtime = http.RequestServices.GetRequiredService<ApiService>().UseEnvironment(http, tenant, environment);
            DeveloperTokens.RequireSandbox(runtime);
            http.RequestServices.GetRequiredService<DeveloperTokens>().RequireIsolation(runtime);
            return await handle(http);
        }
        catch (ApiService.ApiStatusException ex)
        {
            return Error(ex.Status, ex.Code, ex.Message);
        }
        catch (PermissionDeniedException ex)
        {
            return Error(StatusCodes.Status403Forbidden, "Forbidden", ex.Message);
        }
        catch (PackageFormatException ex)
        {
            return Error(StatusCodes.Status400BadRequest, "InvalidPackage", ex.Message);
        }
        catch (PlatformException ex)
        {
            return Error(ex.Message.Contains(DeveloperPublishErrors.NotSandbox, StringComparison.Ordinal) || ex.Message.Contains(Security.SecurityHardeningErrors.SandboxNotIsolated, StringComparison.Ordinal)
                    ? StatusCodes.Status403Forbidden : StatusCodes.Status400BadRequest,
                "Rejected", ex.Message);
        }
    }

    private static object Describe(ExtensionPackage package) => new
    {
        id = package.SystemId,
        extensionId = package.ExtensionId,
        version = package.Version,
        status = package.Status.ToString(),
        report = (package.Report ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
    };

    private static IResult Error(int status, string code, string message) => Results.Json(new { error = new { code, message } }, statusCode: status);
}

/// <summary>
/// The body of <c>POST _dev/token</c>: the browser sign-in's code, the PKCE verifier, the loopback address the code was
/// sent to and the public key (ECDSA P-256, SubjectPublicKeyInfo in base64) the token is bound to.
/// </summary>
public sealed record DeveloperTokenRequest(string? Code, string? CodeVerifier, string? RedirectUri, string? Description, string? PublicKey = null);

/// <summary>The body of <c>POST _dev/debug</c>.</summary>
public sealed record DeveloperDebugRequest(int? Minutes);
