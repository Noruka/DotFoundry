using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using OpenIddict.Abstractions;
using OpenIddict.Core;

namespace DotFoundry.Security.Services;

/// <summary>
/// La aplicación web como cliente OpenID Connect de primera parte de su propio servidor (punto 11 del plan SaaS): entra
/// por <c>/connect/authorize</c> con código y PKCE y su sesión local es la cookie de Identity. Es una aplicación pública
/// (sin secreto) cuyas direcciones de retorno son las de la misma web por la que se entró
/// (<see cref="DotFoundryApplicationManager{TApplication}"/>), así sirve igual en desarrollo, detrás del proxy o con otro dominio.
/// </summary>
public static class FirstPartyClient
{
    public const string ClientId = "dotfoundry-web";
    public const string DisplayName = "DotFoundry web";
    public const string CallbackPath = "/signin-oidc";
    public const string SignedOutCallbackPath = "/signout-callback-oidc";

    /// <summary>¿Es <paramref name="uri"/> la dirección de <paramref name="path"/> en la misma web que atiende la petición?</summary>
    public static bool IsLocal(HttpContext? http, string uri, string path)
    {
        if (http is null || !Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) return false;
        var request = http.Request;
        return string.Equals(parsed.Scheme, request.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(parsed.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase)
            && string.Equals(parsed.AbsolutePath, request.PathBase.Add(path).Value, StringComparison.Ordinal)
            && string.IsNullOrEmpty(parsed.Query) && string.IsNullOrEmpty(parsed.Fragment);
    }
}

/// <summary>
/// El gestor de aplicaciones de OpenIddict con una excepción: para la web (<see cref="FirstPartyClient"/>) la dirección de
/// retorno válida es <c>/signin-oidc</c> (y <c>/signout-callback-oidc</c> al salir) de la misma web que recibe la
/// petición, en vez de una lista fija de dominios. Un atacante no puede usarlo para llevarse un código a otro sitio: el
/// navegador solo llega a esta web por su propio nombre. El resto de clientes, como siempre: su lista registrada.
/// </summary>
public sealed class DotFoundryApplicationManager<TApplication>(
    IOpenIddictApplicationCache<TApplication> cache,
    ILogger<OpenIddictApplicationManager<TApplication>> logger,
    IOptionsMonitor<OpenIddictCoreOptions> options,
    IOpenIddictApplicationStore<TApplication> store,
    IHttpContextAccessor http) : OpenIddictApplicationManager<TApplication>(cache, logger, options, store)
    where TApplication : class
{
    public override async ValueTask<bool> ValidateRedirectUriAsync(TApplication application, string uri, CancellationToken cancellationToken = default)
        => await IsFirstPartyAsync(application, cancellationToken)
            ? FirstPartyClient.IsLocal(http.HttpContext, uri, FirstPartyClient.CallbackPath)
            : await base.ValidateRedirectUriAsync(application, uri, cancellationToken);

    public override async ValueTask<bool> ValidatePostLogoutRedirectUriAsync(TApplication application, string uri, CancellationToken cancellationToken = default)
        => await IsFirstPartyAsync(application, cancellationToken)
            ? FirstPartyClient.IsLocal(http.HttpContext, uri, FirstPartyClient.SignedOutCallbackPath)
            : await base.ValidatePostLogoutRedirectUriAsync(application, uri, cancellationToken);

    private async ValueTask<bool> IsFirstPartyAsync(TApplication application, CancellationToken cancellationToken)
        => await GetClientIdAsync(application, cancellationToken) == FirstPartyClient.ClientId;
}

/// <summary>
/// Canjea el código de la web en <c>/connect/token</c> sin salir del contenedor: la petición va a la dirección en la que
/// escucha el propio servidor (<c>http://localhost:8080</c> en Docker) con el <c>Host</c> y el esquema públicos, para que
/// el emisor del token sea el mismo que vio el navegador. Así no depende de que el contenedor pueda resolver su dominio
/// público ni de que el proxy admita llamadas de vuelta.
/// </summary>
public sealed class LoopbackTokenClient(IServer server, ILogger<LoopbackTokenClient> logger) : IDisposable
{
    private readonly HttpClient _client = new(new HttpClientHandler
    {
        // Solo se llama a sí mismo (localhost): el certificado de desarrollo de Kestrel no es de confianza en el contenedor.
        ServerCertificateCustomValidationCallback = (request, _, _, _) => request.RequestUri is { IsLoopback: true },
        AllowAutoRedirect = false,
    });

    public async Task<OpenIdConnectMessage> RedeemAsync(HttpContext http, OpenIdConnectMessage tokenRequest, CancellationToken cancellationToken)
    {
        var target = new Uri(LocalAddress(http.Request.Scheme), http.Request.PathBase.Add(Endpoints.SecurityEndpoints.TokenPath).Value);
        using var request = new HttpRequestMessage(HttpMethod.Post, target)
        {
            Content = new FormUrlEncodedContent(tokenRequest.Parameters),
        };
        request.Headers.Host = http.Request.Host.Value;
        request.Headers.Add("X-Forwarded-Proto", http.Request.Scheme);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await _client.SendAsync(request, cancellationToken);
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        var message = string.IsNullOrWhiteSpace(json) ? new OpenIdConnectMessage() : new OpenIdConnectMessage(json);
        if (!response.IsSuccessStatusCode || !string.IsNullOrEmpty(message.Error))
        {
            logger.LogWarning("The web sign-in code could not be redeemed: {Status} {Error} {Description}", (int)response.StatusCode, message.Error, message.ErrorDescription);
            throw new InvalidOperationException($"The sign-in could not be completed ({message.Error ?? response.StatusCode.ToString()}).");
        }
        return message;
    }

    /// <summary>
    /// Una dirección de Kestrel con <c>localhost</c> en vez de «todas las interfaces»: la del mismo esquema que la petición
    /// si escucha en él (desarrollo, con HTTPS propio), si no la HTTP (Docker, detrás del proxy que termina el TLS).
    /// </summary>
    private Uri LocalAddress(string scheme)
    {
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
        var chosen = addresses.FirstOrDefault(a => a.StartsWith(scheme + "://", StringComparison.OrdinalIgnoreCase))
            ?? addresses.FirstOrDefault(a => a.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) ?? addresses.FirstOrDefault()
            ?? throw new InvalidOperationException("The server has no listening address.");
        var builder = new UriBuilder(chosen.Replace("://+", "://localhost").Replace("://*", "://localhost")
            .Replace("://[::]", "://localhost").Replace("://0.0.0.0", "://localhost"));
        return new Uri(builder.Uri.GetLeftPart(UriPartial.Authority));
    }

    public void Dispose() => _client.Dispose();
}
