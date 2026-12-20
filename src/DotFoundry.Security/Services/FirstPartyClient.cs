using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using OpenIddict.Abstractions;
using OpenIddict.Core;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// The web application as a first-party OpenID Connect client of its own server: it signs in through
/// <c>/connect/authorize</c> with code and PKCE and its local session is the Identity cookie. It is a public application
/// (no secret) whose redirect URIs are those of the same site the request came in through
/// (<see cref="DotFoundryApplicationManager{TApplication}"/>), so it works the same in development, behind the proxy or
/// on another domain.
/// </summary>
public static class FirstPartyClient
{
    public const string ClientId = "dotfoundry-web";
    public const string DisplayName = "DotFoundry web";
    public const string CallbackPath = "/signin-oidc";
    public const string SignedOutCallbackPath = "/signout-callback-oidc";

    /// <summary>
    /// Whether <paramref name="uri"/> is the address of <paramref name="path"/> on the same site serving the request.
    /// </summary>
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
/// The OpenIddict application manager with two changes. For the web app (<see cref="FirstPartyClient"/>) the valid
/// redirect URI is <c>/signin-oidc</c> (and <c>/signout-callback-oidc</c> on sign-out) on the same site that receives
/// the request, instead of a fixed list of domains: an attacker cannot use it to send a code to another site, because
/// the browser only reaches this site by its own name. For M2M clients the secret is checked against the client's active
/// credentials (<see cref="ApiClientCredential"/>) instead of the application's single secret; the one that matched is
/// recorded in <see cref="ApiClientCredentialMatch"/> so the token carries it.
/// </summary>
public sealed class DotFoundryApplicationManager<TApplication>(
    IOpenIddictApplicationCache<TApplication> cache,
    ILogger<OpenIddictApplicationManager<TApplication>> logger,
    IOptionsMonitor<OpenIddictCoreOptions> options,
    IOpenIddictApplicationStore<TApplication> store,
    IHttpContextAccessor http,
    IServiceProvider services) : OpenIddictApplicationManager<TApplication>(cache, logger, options, store), IClientSecretHasher
    where TApplication : class
{
    private static readonly TimeSpan LastUsedPrecision = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan InactiveLogWindow = TimeSpan.FromDays(30);

    public override async ValueTask<bool> ValidateRedirectUriAsync(TApplication application, string uri, CancellationToken cancellationToken = default)
        => await IsFirstPartyAsync(application, cancellationToken)
            ? FirstPartyClient.IsLocal(http.HttpContext, uri, FirstPartyClient.CallbackPath)
            : await base.ValidateRedirectUriAsync(application, uri, cancellationToken);

    public override async ValueTask<bool> ValidatePostLogoutRedirectUriAsync(TApplication application, string uri, CancellationToken cancellationToken = default)
        => await IsFirstPartyAsync(application, cancellationToken)
            ? FirstPartyClient.IsLocal(http.HttpContext, uri, FirstPartyClient.SignedOutCallbackPath)
            : await base.ValidatePostLogoutRedirectUriAsync(application, uri, cancellationToken);

    public override async ValueTask<bool> ValidateClientSecretAsync(TApplication application, string secret, CancellationToken cancellationToken = default)
    {
        var db = services.GetService<SecurityDbContext>();
        if (db is null || await IsFirstPartyAsync(application, cancellationToken) || !Guid.TryParse(await GetIdAsync(application, cancellationToken), out var id))
            return await base.ValidateClientSecretAsync(application, secret, cancellationToken);
        if (string.IsNullOrEmpty(secret)) return false;
        var now = (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        // Active ones first; recently revoked or expired ones are only tried to log why a known secret was rejected.
        var recent = now - InactiveLogWindow;
        var credentials = (await db.ApiClientCredentials.AsNoTracking()
                .Where(c => c.ApplicationId == id && (c.RevokedAt == null || c.RevokedAt > recent) && (c.ExpiresAt == null || c.ExpiresAt > recent))
                .ToListAsync(cancellationToken))
            .OrderByDescending(c => c.IsActive(now)).ThenByDescending(c => c.CreatedAt).ToList();
        foreach (var credential in credentials)
        {
            if (!await ValidateClientSecretAsync(secret, credential.SecretHash, cancellationToken)) continue;
            if (!credential.IsActive(now))
            {
                Logger.LogWarning("{Code}: API client {Client} used its credential {Credential}, which is {State}.", ApiCredentialErrors.Inactive, id, credential.Name,
                    credential.RevokedAt is null ? "expired" : "revoked");
                return false;
            }
            if (services.GetService<ApiClientCredentialMatch>() is { } match)
                match.CredentialId = credential.Id;
            if (credential.LastUsedAt is not { } used || now - used > LastUsedPrecision)
                await db.ApiClientCredentials.Where(c => c.Id == credential.Id).ExecuteUpdateAsync(c => c.SetProperty(x => x.LastUsedAt, now), cancellationToken);
            return true;
        }
        return false;
    }

    public ValueTask<string> HashAsync(string secret, CancellationToken cancellationToken = default) => ObfuscateClientSecretAsync(secret, cancellationToken);

    private async ValueTask<bool> IsFirstPartyAsync(TApplication application, CancellationToken cancellationToken)
        => await GetClientIdAsync(application, cancellationToken) == FirstPartyClient.ClientId;
}

/// <summary>Hashes a client secret the way OpenIddict stores its own.</summary>
public interface IClientSecretHasher
{
    ValueTask<string> HashAsync(string secret, CancellationToken cancellationToken = default);
}

/// <summary>The credential whose secret authenticated the client in this request.</summary>
public sealed class ApiClientCredentialMatch
{
    public Guid? CredentialId { get; set; }
}

/// <summary>
/// Redeems the web app's code at <c>/connect/token</c> without leaving the container: the request goes to the address the
/// server itself listens on (<c>http://localhost:8080</c> in Docker) with the public <c>Host</c> and scheme, so the
/// token issuer is the same one the browser saw. This way it does not depend on the container resolving its public
/// domain or on the proxy allowing hairpin calls.
/// </summary>
public sealed class LoopbackTokenClient(IServer server, ILogger<LoopbackTokenClient> logger) : IDisposable
{
    private readonly HttpClient _client = new(new HttpClientHandler
    {
        // It only calls itself (localhost): Kestrel's development certificate is not trusted inside the container.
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
    /// A Kestrel address with <c>localhost</c> instead of "all interfaces": the one with the request's scheme if it
    /// listens on it (development, with its own HTTPS), otherwise the HTTP one (Docker, behind the TLS-terminating proxy).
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
