using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using DotFoundry.Security.Endpoints;

namespace DotFoundry.Security.Services;

/// <summary>
/// HTTP Basic with an M2M client's <c>client_id</c> and secret (<see cref="SecurityDefaults.ClientBasicScheme"/>): NuGet
/// cannot send a token, so the symbol feed accepts the client's credentials directly. The identity is the same one its
/// token would carry (roles, environments, organization, credential). Without the header it does nothing; on a challenge it asks for
/// Basic so NuGet sends the credentials of its <c>nuget.config</c>.
/// </summary>
public sealed class ClientBasicAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    IOpenIddictApplicationManager applications, ApiClientService clients)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!AuthenticationHeaderValue.TryParse(Request.Headers.Authorization, out var header)
            || !string.Equals(header.Scheme, "Basic", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(header.Parameter))
            return AuthenticateResult.NoResult();
        if (Parse(header.Parameter) is not var (clientId, secret))
            return AuthenticateResult.Fail("Malformed Basic credentials.");
        var application = await applications.FindByClientIdAsync(clientId, Context.RequestAborted);
        if (application is null || !await applications.ValidateClientSecretAsync(application, secret, Context.RequestAborted))
        {
            Logger.LogWarning("Symbol feed: wrong client id or secret for {Client} from {Address}.", clientId, Context.Connection.RemoteIpAddress);
            return AuthenticateResult.Fail("Unknown client or wrong secret.");
        }
        var identity = await SecurityEndpoints.ClientIdentityAsync(applications, clients, application, Context.RequestServices.GetService<ApiClientCredentialMatch>()?.CredentialId);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.Append("WWW-Authenticate", "Basic realm=\"DotFoundry\", charset=\"UTF-8\"");
        return Task.CompletedTask;
    }

    /// <summary>The client id and secret of a Basic header value, or null if it is not <c>base64(id:secret)</c>.</summary>
    public static (string ClientId, string Secret)? Parse(string parameter)
    {
        try
        {
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(parameter));
            var colon = text.IndexOf(':');
            return colon <= 0 || colon == text.Length - 1 ? null : (text[..colon], text[(colon + 1)..]);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
