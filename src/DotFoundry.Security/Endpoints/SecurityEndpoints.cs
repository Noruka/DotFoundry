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
/// Endpoints HTTP de la seguridad (punto 11 del plan SaaS, 15/10/2026): la pantalla de inicio de sesión abre la sesión del
/// servidor de identidad (<c>/account/signin</c>, con un ticket de un solo uso) y la web entra por OpenID Connect contra
/// él: <c>/account/challenge</c> → <c>/connect/authorize</c> (código y PKCE) → <c>/signin-oidc</c>, que deja la cookie de
/// Identity. <c>/connect/token</c> canjea ese código y emite los tokens de los clientes M2M (<c>client_credentials</c>);
/// <c>/connect/logout</c> cierra las dos sesiones y <c>/connect/userinfo</c> dice quién es el portador. <c>/api/me</c>
/// es la plantilla de los endpoints de la API.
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
        // Lo que no existe bajo /connect o /api es un 404 de verdad: sin esto lo recogería la ruta comodín de las
        // páginas (PageHost, /{*Path}) y un cliente vería la web con «Page not found» y estado 200.
        endpoints.Map("/connect/{**rest}", () => Results.NotFound()).AllowAnonymous();
        endpoints.Map("/api/{**rest}", () => Results.NotFound()).AllowAnonymous();
        return endpoints;
    }

    /// <summary>
    /// Canjea el ticket que emitió la pantalla de inicio de sesión y abre la sesión del servidor de identidad; la vuelta
    /// suele ser <c>/connect/authorize</c>, que con esa sesión ya emite el código para la web.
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
        // El idioma y la región del usuario (punto 17) quedan en la cookie de cultura desde el primer pintado.
        UserCultures.Apply(http, user);
        return Results.LocalRedirect(Local(returnUrl));
    }

    /// <summary>Aplica el idioma y la región guardados del usuario («My settings») y vuelve, con recarga completa, a donde estaba.</summary>
    private static async Task<IResult> CultureAsync(HttpContext http, string? returnUrl, UserManager<AppUser> users)
    {
        var id = http.User.FindFirstValue(Claims.Subject) ?? http.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (id is not null && await users.FindByIdAsync(id) is { } user)
            UserCultures.Apply(http, user);
        return Results.LocalRedirect(Local(returnUrl));
    }

    /// <summary>El sello de seguridad de Identity en la sesión del servidor: si cambia (contraseña, bloqueo), la sesión deja de valer.</summary>
    private const string SecurityStampClaim = "dotfoundry:security_stamp";

    /// <summary>
    /// Iniciar sesión con el proveedor. <c>prompt</c> admite <c>select_account</c> («Cambiar de cuenta», muestra el selector
    /// de cuentas del proveedor) y <c>login</c> (vuelve a pedir la contraseña); cualquier otro valor se ignora (26/11/2026).
    /// </summary>
    private static IResult Challenge(string? returnUrl, string? prompt)
    {
        var properties = new OpenIdConnectChallengeProperties { RedirectUri = Local(returnUrl) };
        if (prompt is SelectAccountPrompt or LoginPrompt) properties.Prompt = prompt;
        return Results.Challenge(properties, [SecurityDefaults.OidcScheme]);
    }

    /// <summary>El <c>prompt</c> de «Cambiar de cuenta».</summary>
    public const string SelectAccountPrompt = "select_account";

    /// <summary>El <c>prompt</c> que vuelve a pedir la contraseña.</summary>
    public const string LoginPrompt = "login";

    /// <summary>
    /// Salir: se cierran la sesión de la web y la del servidor de identidad. Con un proveedor externo (el Hub o el modo Oidc, 26/11/2026)
    /// también la del proveedor, que cierra todas las cuentas guardadas en el navegador y vuelve a la pantalla de entrada.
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
    /// <c>/connect/authorize</c>: con sesión en el servidor (y su sello de seguridad vigente) emite el código; sin ella,
    /// manda a la pantalla de inicio de sesión, que vuelve aquí. Los clientes los da de alta la plataforma, así que no
    /// hay pantalla de consentimiento.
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
            // A iniciar sesión y de vuelta aquí con los mismos parámetros (sin prompt=login, para no pedirlo otra vez).
            var parameters = (http.Request.HasFormContentType ? http.Request.Form.AsEnumerable() : http.Request.Query.AsEnumerable())
                .Where(p => p.Key != Parameters.Prompt)
                .Select(p => KeyValuePair.Create(p.Key, p.Value.ToString()));
            var back = http.Request.PathBase + AuthorizePath + QueryString.Create(parameters!);
            return Results.Redirect($"{LoginPath}?returnUrl={Uri.EscapeDataString(back)}");
        }
        return Results.SignIn(new ClaimsPrincipal(await UserIdentityAsync(users, user!, request.GetScopes())), properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>La identidad de una persona en sus tokens: id, nombre, correo y roles según los ámbitos pedidos.</summary>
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
    /// <c>/connect/logout</c>: cierra la sesión de la web y la del servidor, y vuelve a donde diga el cliente (o al inicio de
    /// sesión). Solo con un <c>id_token_hint</c> que OpenIddict validó (03/12/2026, auditoría S-10): sin él, un enlace o una
    /// imagen de otro sitio podría cerrar la sesión de quien lo abre; entonces no se cierra nada y se vuelve al inicio. La
    /// aplicación cierra la suya con <see cref="SignOutPath"/> y un ticket.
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

    /// <summary><c>/connect/userinfo</c>: los datos del portador del token, según sus ámbitos.</summary>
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
    /// La identidad de un cliente M2M: la que lleva su token y la que recibe un trabajo que pidió (03/12/2026, auditoría
    /// S-02, <see cref="Services.UserImpersonation"/>): roles, entornos y organización leídos de nuevo.
    /// </summary>
    public static async Task<ClaimsIdentity> ClientIdentityAsync(IOpenIddictApplicationManager applications, ApiClientService clients, object application)
    {
        var id = Guid.Parse((await applications.GetIdAsync(application))!);
        var clientId = await applications.GetClientIdAsync(application);
        var identity = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role);
        identity.SetClaim(Claims.Subject, id.ToString());
        identity.SetClaim(Claims.Name, await applications.GetDisplayNameAsync(application));
        identity.SetClaim(SecurityClaims.DisplayName, await applications.GetDisplayNameAsync(application));
        identity.SetClaim(SecurityDefaults.ClientIdClaim, clientId);
        identity.SetClaim(ActiveApiClients.StampClaim, ActiveApiClients.StampOf(application));
        identity.SetClaims(Claims.Role, [.. await clients.RolesOfAsync(id)]);
        // Un cliente limitado a unos entornos lo lleva en el token; la API OData lo comprueba en cada petición.
        identity.SetClaims(DotFoundry.Runtime.Api.ApiService.EnvironmentClaim, [.. await clients.EnvironmentsOfAsync(application)]);
        // El cliente de una organización (26/11/2026) solo entra en los entornos de esa organización.
        if (await clients.OrganizationOfAsync(application) is { } organization)
            identity.SetClaim(DotFoundry.Runtime.Api.ApiService.OrganizationClaim, organization);
        return identity;
    }

    /// <summary>Solo rutas locales, para que el retorno no lleve a otro sitio.</summary>
    public static string Local(string? returnUrl)
        => !string.IsNullOrEmpty(returnUrl) && returnUrl[0] == '/' && (returnUrl.Length == 1 || returnUrl[1] is not ('/' or '\\'))
           && !returnUrl.Any(char.IsControl) ? returnUrl : "/";

    /// <summary>
    /// <c>/connect/token</c>: el código de la web (con PKCE; los datos de la persona se vuelven a leer, por si cambiaron) y
    /// client credentials para los clientes M2M; cualquier otro grant se rechaza.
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
            // El cliente ya fue autenticado por OpenIddict (client_id + client_secret); aquí se decide qué lleva el token.
            var application = await applications.FindByClientIdAsync(request.ClientId!) ?? throw new InvalidOperationException("The application cannot be found.");
            var identity = await ClientIdentityAsync(applications, clients, application);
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

    /// <summary>Quién lleva el token y qué tablas puede leer: la primera API de la plataforma y la plantilla de las siguientes.</summary>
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
