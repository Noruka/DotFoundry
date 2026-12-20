using System.Security.Claims;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Data;
using DotFoundry.Security.Model;
using DotFoundry.Security.Services;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace DotFoundry.Security.Endpoints;

/// <summary>
/// Security HTTP endpoints: the sign-in screen opens the identity server session (<c>/account/signin</c>, with a
/// single-use ticket) and the web app signs in with OpenID Connect against it: <c>/account/challenge</c> →
/// <c>/connect/authorize</c> (code and PKCE) → <c>/signin-oidc</c>, which sets the Identity cookie.
/// <c>/connect/token</c> redeems that code and issues tokens for M2M clients (<c>client_credentials</c>);
/// <c>/connect/logout</c> ends both sessions and <c>/connect/userinfo</c> says who the bearer is. <c>/api/me</c>
/// is the template for API endpoints.
/// </summary>
public static class SecurityEndpoints
{
    public const string LoginPath = "/account/login";
    public const string SignInPath = "/account/signin";
    public const string SignOutPath = "/account/signout";
    public const string ChallengePath = "/account/challenge";
    public const string AuthorizePath = "/connect/authorize";
    public const string TokenPath = "/connect/token";
    public const string EndSessionPath = "/connect/logout";
    public const string UserInfoPath = "/connect/userinfo";

    public static IEndpointRouteBuilder MapDotFoundrySecurity(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(SignInPath, SignInAsync).AllowAnonymous();
        endpoints.MapGet(SignOutPath, SignOutAsync).AllowAnonymous();
        endpoints.MapGet(UserCultures.Path, CultureAsync).RequireAuthorization();
        endpoints.MapGet(ChallengePath, Challenge).AllowAnonymous();
        endpoints.MapMethods(AuthorizePath, [HttpMethods.Get, HttpMethods.Post], AuthorizeAsync).AllowAnonymous().DisableAntiforgery();
        endpoints.MapPost(TokenPath, ExchangeAsync).AllowAnonymous();
        endpoints.MapMethods(EndSessionPath, [HttpMethods.Get, HttpMethods.Post], EndSessionAsync).AllowAnonymous().DisableAntiforgery();
        endpoints.MapMethods(UserInfoPath, [HttpMethods.Get, HttpMethods.Post], UserInfoAsync).AllowAnonymous().DisableAntiforgery();
        endpoints.MapGet("/api/me", Me).RequireAuthorization(SecurityDefaults.ApiPolicy);
        // Anything missing under /connect or /api is a real 404: otherwise the pages catch-all route (PageHost,
        // /{*Path}) would pick it up and a client would get the web app with "Page not found" and status 200.
        endpoints.Map("/connect/{**rest}", () => Results.NotFound()).AllowAnonymous();
        endpoints.Map("/api/{**rest}", () => Results.NotFound()).AllowAnonymous();
        return endpoints;
    }

    /// <summary>
    /// Redeems the ticket issued by the sign-in screen and opens the identity server session; the return URL is
    /// usually <c>/connect/authorize</c>, which with that session issues the code for the web app.
    /// </summary>
    private static async Task<IResult> SignInAsync(HttpContext http, string? ticket, string? returnUrl, LoginTickets tickets, UserManager<AppUser> users)
    {
        var opened = tickets.Redeem(ticket, LoginTickets.SignIn);
        if (opened is null)
            return Results.Redirect($"{LoginPath}?expired=1");
        var user = await users.FindByIdAsync(opened.UserId.ToString());
        if (user is null || await users.IsLockedOutAsync(user))
            return Results.Redirect(LoginPath);
        var identity = new ClaimsIdentity(SecurityDefaults.SsoScheme, Claims.Name, Claims.Role);
        identity.AddClaim(new Claim(Claims.Subject, user.Id.ToString()));
        identity.AddClaim(new Claim(Claims.Name, user.Email ?? user.UserName ?? ""));
        identity.AddClaim(new Claim(SecurityStampClaim, await users.GetSecurityStampAsync(user)));
        await http.SignInAsync(SecurityDefaults.SsoScheme, new ClaimsPrincipal(identity), new AuthenticationProperties { IsPersistent = opened.Persistent });
        // The user's language and region go into the culture cookie so the first render already uses them.
        UserCultures.Apply(http, user);
        return Results.LocalRedirect(Local(returnUrl));
    }

    /// <summary>
    /// Applies the user's saved language and region ("My settings") and returns, with a full reload, to where they
    /// were: <c>returnUrl</c>, or else the page that linked here.
    /// </summary>
    private static async Task<IResult> CultureAsync(HttpContext http, string? returnUrl, UserManager<AppUser> users)
    {
        var id = http.User.FindFirstValue(Claims.Subject) ?? http.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (id is not null && await users.FindByIdAsync(id) is { } user)
            UserCultures.Apply(http, user);
        return Results.LocalRedirect(Local(returnUrl ?? ReferrerPath(http)));
    }

    /// <summary>
    /// The path and query of the <c>Referer</c> header, or null. Only the path is kept, so it always stays on this site
    /// (behind a proxy the referrer's scheme and host may not match the request's).
    /// </summary>
    private static string? ReferrerPath(HttpContext http)
        => Uri.TryCreate(http.Request.Headers.Referer.ToString(), UriKind.Absolute, out var referrer) && referrer.Scheme is "http" or "https"
            ? referrer.PathAndQuery
            : null;

    /// <summary>
    /// Identity's security stamp in the server session: if it changes (password, lockout), the session is no longer
    /// valid.
    /// </summary>
    private const string SecurityStampClaim = "dotfoundry:security_stamp";

    /// <summary>
    /// Signs in with the provider. <c>prompt</c> accepts <c>select_account</c> ("Switch account", shows the provider's
    /// account picker) and <c>login</c> (asks for the password again); any other value is ignored.
    /// </summary>
    private static IResult Challenge(string? returnUrl, string? prompt)
    {
        var properties = new OpenIdConnectChallengeProperties { RedirectUri = Local(returnUrl) };
        if (prompt is SelectAccountPrompt or LoginPrompt) properties.Prompt = prompt;
        return Results.Challenge(properties, [SecurityDefaults.OidcScheme]);
    }

    /// <summary>The "Switch account" <c>prompt</c>.</summary>
    public const string SelectAccountPrompt = "select_account";

    /// <summary>The <c>prompt</c> that asks for the password again.</summary>
    public const string LoginPrompt = "login";

    /// <summary>
    /// Signs out of the web app and the identity server. With an external provider (Oidc mode) also of the
    /// provider, which signs out every account saved in the browser and returns to the sign-in screen.
    /// </summary>
    private static async Task<IResult> SignOutAsync(HttpContext http, string? ticket, LoginTickets tickets, SignInManager<AppUser> signIn, PlatformIdentityOptions identity)
    {
        if (tickets.Redeem(ticket, LoginTickets.SignOut) is null)
            return Results.Redirect("/");
        await signIn.SignOutAsync();
        await http.SignOutAsync(SecurityDefaults.SsoScheme);
        if (identity.ExternalSignIn)
            return Results.SignOut(new AuthenticationProperties { RedirectUri = LoginPath }, [SecurityDefaults.OidcScheme]);
        return Results.Redirect(LoginPath);
    }

    /// <summary>
    /// <c>/connect/authorize</c>: with a server session (and a current security stamp) issues the code; without one,
    /// redirects to the sign-in screen, which comes back here. Clients are registered by the platform, so there is no
    /// consent screen.
    /// </summary>
    private static async Task<IResult> AuthorizeAsync(HttpContext http, UserManager<AppUser> users)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("The OpenIddict request cannot be retrieved.");
        var session = await http.AuthenticateAsync(SecurityDefaults.SsoScheme);
        var user = session.Succeeded ? await users.FindByIdAsync(session.Principal!.FindFirstValue(Claims.Subject) ?? "") : null;
        var valid = user is not null && !await users.IsLockedOutAsync(user)
            && session.Principal!.FindFirstValue(SecurityStampClaim) == await users.GetSecurityStampAsync(user);
        if (!valid || request.HasPromptValue(PromptValues.Login))
        {
            if (request.HasPromptValue(PromptValues.None))
                return Forbid(Errors.LoginRequired, "The user is not signed in.");
            if (session.Succeeded)
                await http.SignOutAsync(SecurityDefaults.SsoScheme);
            // Sign in and come back here with the same parameters (without prompt=login, so it is not asked again).
            var parameters = (http.Request.HasFormContentType ? http.Request.Form.AsEnumerable() : http.Request.Query.AsEnumerable())
                .Where(p => p.Key != Parameters.Prompt)
                .Select(p => KeyValuePair.Create(p.Key, p.Value.ToString()));
            var back = http.Request.PathBase + AuthorizePath + QueryString.Create(parameters!);
            return Results.Redirect($"{LoginPath}?returnUrl={Uri.EscapeDataString(back)}");
        }
        return Results.SignIn(new ClaimsPrincipal(await UserIdentityAsync(users, user!, request.GetScopes())), properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// A person's identity in their tokens: id, name, email and roles according to the requested scopes.
    /// </summary>
    private static async Task<ClaimsIdentity> UserIdentityAsync(UserManager<AppUser> users, AppUser user, IEnumerable<string> scopes)
    {
        var identity = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role);
        identity.SetClaim(Claims.Subject, user.Id.ToString());
        identity.SetClaim(Claims.Name, string.IsNullOrWhiteSpace(user.DisplayName) ? user.Email : user.DisplayName);
        identity.SetClaim(SecurityClaims.DisplayName, string.IsNullOrWhiteSpace(user.DisplayName) ? user.Email : user.DisplayName);
        identity.SetClaim(Claims.Email, user.Email);
        identity.SetClaim(Claims.PreferredUsername, user.UserCode);
        identity.SetClaim(SecurityClaims.UserCode, user.UserCode);
        identity.SetClaims(Claims.Role, [.. await users.GetRolesAsync(user)]);
        identity.SetScopes(scopes);
        identity.SetDestinations(claim => claim.Type switch
        {
            Claims.Name or SecurityClaims.DisplayName or Claims.PreferredUsername or SecurityClaims.UserCode when identity.HasScope(Scopes.Profile) => [Destinations.AccessToken, Destinations.IdentityToken],
            Claims.Email when identity.HasScope(Scopes.Email) => [Destinations.AccessToken, Destinations.IdentityToken],
            Claims.Role when identity.HasScope(Scopes.Roles) => [Destinations.AccessToken, Destinations.IdentityToken],
            Claims.Subject => [Destinations.AccessToken, Destinations.IdentityToken],
            _ => [Destinations.AccessToken],
        });
        return identity;
    }

    /// <summary>
    /// <c>/connect/logout</c>: ends the web app and server sessions and returns to where the client says (or to sign-in).
    /// Only with an <c>id_token_hint</c> validated by OpenIddict: without it, a link or an image on another site could sign
    /// out whoever opens it, so nothing is signed out and the user goes back to the start. The application signs out
    /// of its own session with <see cref="SignOutPath"/> and a ticket.
    /// </summary>
    private static async Task<IResult> EndSessionAsync(HttpContext http, SignInManager<AppUser> signIn)
    {
        var request = http.GetOpenIddictServerRequest();
        if (string.IsNullOrEmpty(request?.IdTokenHint))
            return Results.Redirect("/");
        await signIn.SignOutAsync();
        await http.SignOutAsync(SecurityDefaults.SsoScheme);
        return Results.SignOut(new AuthenticationProperties { RedirectUri = LoginPath }, [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
    }

    /// <summary><c>/connect/userinfo</c>: the token bearer's data, according to its scopes.</summary>
    private static async Task<IResult> UserInfoAsync(HttpContext http, UserManager<AppUser> users)
    {
        var result = await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var user = result.Principal is { } principal ? await users.FindByIdAsync(principal.GetClaim(Claims.Subject) ?? "") : null;
        if (user is null)
            return Results.Challenge(new AuthenticationProperties(new Dictionary<string, string?>
            {
                [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.InvalidToken,
                [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = "The token does not belong to a user.",
            }), [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
        var claims = new Dictionary<string, object?>(StringComparer.Ordinal) { [Claims.Subject] = user.Id.ToString() };
        var scopes = result.Principal!;
        if (scopes.HasScope(Scopes.Profile))
        {
            claims[Claims.Name] = string.IsNullOrWhiteSpace(user.DisplayName) ? user.Email : user.DisplayName;
            claims[Claims.PreferredUsername] = user.UserCode;
        }
        if (scopes.HasScope(Scopes.Email)) claims[Claims.Email] = user.Email;
        if (scopes.HasScope(Scopes.Roles)) claims[Claims.Role] = await users.GetRolesAsync(user);
        return Results.Ok(claims);
    }

    /// <summary>
    /// The identity of an M2M client: the one in its token and the one a job it requested runs as
    /// (<see cref="Services.UserImpersonation"/>): roles, environments and organization, read fresh.
    /// </summary>
    public static async Task<ClaimsIdentity> ClientIdentityAsync(IOpenIddictApplicationManager applications, ApiClientService clients, object application, Guid? credentialId = null)
    {
        var id = Guid.Parse((await applications.GetIdAsync(application))!);
        var clientId = await applications.GetClientIdAsync(application);
        var identity = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role);
        identity.SetClaim(Claims.Subject, id.ToString());
        identity.SetClaim(Claims.Name, await applications.GetDisplayNameAsync(application));
        identity.SetClaim(SecurityClaims.DisplayName, await applications.GetDisplayNameAsync(application));
        identity.SetClaim(SecurityDefaults.ClientIdClaim, clientId);
        identity.SetClaim(ActiveApiClients.StampClaim, ActiveApiClients.StampOf(application));
        if (credentialId is { } credential)
            identity.SetClaim(ActiveApiClients.CredentialClaim, credential.ToString());
        identity.SetClaims(Claims.Role, [.. await clients.RolesOfAsync(id)]);
        // A client limited to some environments carries them in the token; the OData API checks them on every request.
        identity.SetClaims(DotFoundry.Runtime.Api.ApiService.EnvironmentClaim, [.. await clients.EnvironmentsOfAsync(application)]);
        // An organization's client only gets into that organization's environments.
        if (await clients.OrganizationOfAsync(application) is { } organization)
            identity.SetClaim(DotFoundry.Runtime.Api.ApiService.OrganizationClaim, organization);
        return identity;
    }

    /// <summary>Local paths only, so the return URL cannot lead to another site.</summary>
    public static string Local(string? returnUrl)
        => !string.IsNullOrEmpty(returnUrl) && returnUrl[0] == '/' && (returnUrl.Length == 1 || returnUrl[1] is not ('/' or '\\'))
           && !returnUrl.Any(char.IsControl) ? returnUrl : "/";

    /// <summary>
    /// <c>/connect/token</c>: the web app's code (with PKCE; the person's data is read again in case it changed) and
    /// client credentials for M2M clients; any other grant is rejected.
    /// </summary>
    private static async Task<IResult> ExchangeAsync(HttpContext http, IOpenIddictApplicationManager applications, ApiClientService clients, UserManager<AppUser> users)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("The OpenIddict request cannot be retrieved.");
        if (request.IsAuthorizationCodeGrantType())
        {
            var result = await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            var user = result.Principal is { } principal ? await users.FindByIdAsync(principal.GetClaim(Claims.Subject) ?? "") : null;
            if (user is null || await users.IsLockedOutAsync(user))
                return Forbid(Errors.InvalidGrant, "The user can no longer sign in.");
            return Results.SignIn(new ClaimsPrincipal(await UserIdentityAsync(users, user, result.Principal!.GetScopes())), properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }
        if (request.IsClientCredentialsGrantType())
        {
            // OpenIddict has already authenticated the client (client_id + client_secret); here we decide what the
            // token carries.
            var application = await applications.FindByClientIdAsync(request.ClientId!) ?? throw new InvalidOperationException("The application cannot be found.");
            var identity = await ClientIdentityAsync(applications, clients, application, (http.RequestServices.GetService(typeof(ApiClientCredentialMatch)) as ApiClientCredentialMatch)?.CredentialId);
            identity.SetScopes(request.GetScopes());
            identity.SetDestinations(_ => [Destinations.AccessToken]);
            return Results.SignIn(new ClaimsPrincipal(identity), properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }
        return Forbid(Errors.UnsupportedGrantType, "The grant type is not supported.");
    }

    private static IResult Forbid(string error, string description) => Results.Forbid(
        new AuthenticationProperties(new Dictionary<string, string?>
        {
            [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
            [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
        }),
        [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

    /// <summary>
    /// Who holds the token and which tables they can read: the platform's first API and the template for the next ones.
    /// </summary>
    private static IResult Me(ICurrentUser user, IPermissions permissions, IMetadataModelProvider models) => Results.Ok(new
    {
        id = user.UserId,
        name = user.DisplayName,
        clientId = user.Principal.FindFirstValue(SecurityDefaults.ClientIdClaim),
        roles = user.Roles,
        isSuper = permissions.IsSuper,
        tables = models.Current.Tables
            .Where(t => permissions.Can(t.ClrType, TablePermission.Read))
            .Select(t => new { name = PrincipalPermissions.TableName(t), caption = t.Caption })
            .OrderBy(t => t.name),
    });
}
