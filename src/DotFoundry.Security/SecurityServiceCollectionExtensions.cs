using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Server;
using OpenIddict.Validation.AspNetCore;
using DotFoundry.Extensions;
using DotFoundry.Security.Endpoints;
using DotFoundry.Security.Model;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime;
using DotFoundry.Security.Services;

namespace DotFoundry.Security;

public static class SecurityServiceCollectionExtensions
{
    /// <summary>
    /// Registra la seguridad de la plataforma: usuarios locales con ASP.NET Core Identity en PostgreSQL, OpenIddict como
    /// servidor OpenID Connect (la web entra por <c>/connect/authorize</c> con código y PKCE y su sesión es la cookie de
    /// Identity; los clientes de la API, máquina a máquina con client credentials; tokens JWT firmados), los permisos RBAC (<see cref="IPermissions"/>), el usuario actual (<see cref="ICurrentUser"/>)
    /// y, si hay carpeta de claves, Data Protection persistente. Se llama después de <c>AddDotFoundryPlatform</c>.
    /// </summary>
    public static IHostApplicationBuilder AddDotFoundrySecurity(this IHostApplicationBuilder builder, string connectionStringName = "dotfoundry")
    {
        var services = builder.Services;
        var configuration = builder.Configuration;
        var connectionString = configuration.GetConnectionString(connectionStringName)
            ?? throw new InvalidOperationException($"Connection string '{connectionStringName}' is missing.");

        // De dónde salen las personas (24/11/2026; modo Oidc, 26/11/2026). Se lee antes que nada: cambia el inicio de sesión.
        var identity = new PlatformIdentityOptions();
        configuration.GetSection(PlatformIdentityOptions.Section).Bind(identity);
        if (identity.Mode == IdentityMode.Oidc)
            OidcSignIn.Validate(identity.Oidc, builder.Environment.IsDevelopment());
        services.AddSingleton(identity);

        services.AddOptions<SecurityOptions>().Bind(configuration.GetSection(SecurityOptions.Section)).PostConfigure(options =>
        {
            // Variables de entorno cortas para Coolify, además de la sección Security de la configuración.
            options.KeysPath = Environment.GetEnvironmentVariable("DOTFOUNDRY_KEYS_PATH") ?? options.KeysPath;
            options.Admin.Email = Environment.GetEnvironmentVariable("DOTFOUNDRY_ADMIN_EMAIL") ?? options.Admin.Email;
            options.Admin.Password = Environment.GetEnvironmentVariable("DOTFOUNDRY_ADMIN_PASSWORD") ?? options.Admin.Password;
            options.Admin.Name = Environment.GetEnvironmentVariable("DOTFOUNDRY_ADMIN_NAME") ?? options.Admin.Name;
            options.Admin.Subject = Environment.GetEnvironmentVariable("DOTFOUNDRY_ADMIN_SUBJECT") ?? options.Admin.Subject;
        });
        var keysPath = Environment.GetEnvironmentVariable("DOTFOUNDRY_KEYS_PATH") ?? configuration[$"{SecurityOptions.Section}:KeysPath"];

        var dataProtection = services.AddDataProtection().SetApplicationName("DotFoundry");
        if (!string.IsNullOrWhiteSpace(keysPath))
        {
            Directory.CreateDirectory(keysPath);
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysPath));
        }

        services.AddDbContext<SecurityDbContext>(options =>
        {
            options.UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__migrations", SecurityDefaults.Schema));
            options.UseOpenIddict<Guid>();
        });

        services.AddIdentity<AppUser, AppRole>(options =>
            {
                options.User.RequireUniqueEmail = true;
                // Doce caracteres como mínimo (03/12/2026, auditoría S-04): la longitud es lo que más protege; sin reglas de
                // mayúsculas o símbolos, que solo llevan a contraseñas previsibles.
                options.Password.RequiredLength = 12;
                options.Password.RequireNonAlphanumeric = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireDigit = false;
                options.Lockout.MaxFailedAccessAttempts = 10;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
            })
            .AddEntityFrameworkStores<SecurityDbContext>()
            .AddClaimsPrincipalFactory<AppClaimsPrincipalFactory>()
            .AddDefaultTokenProviders();
        services.ConfigureApplicationCookie(cookie =>
        {
            // Sin sesión en la web se inicia sesión por OpenID Connect contra el propio servidor (que a su vez, sin sesión
            // propia, enseña la pantalla de inicio de sesión).
            cookie.LoginPath = SecurityEndpoints.ChallengePath;
            cookie.AccessDeniedPath = "/account/denied";
            cookie.ExpireTimeSpan = TimeSpan.FromDays(14);
            cookie.SlidingExpiration = true;
            // Una llamada a la API o a OpenIddict sin sesión recibe 401, no una redirección a la pantalla de inicio de sesión.
            cookie.Events.OnRedirectToLogin = context =>
            {
                if (context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments("/connect/token"))
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                else
                    context.Response.Redirect(context.RedirectUri);
                return Task.CompletedTask;
            };
        });
        // Cada cinco minutos la cookie se contrasta con el sello de seguridad: un bloqueo o un cambio de roles llega en ese plazo.
        services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.FromMinutes(5));

        services.AddAuthentication()
            // La sesión del servidor de identidad: quién se identificó en la pantalla de inicio de sesión.
            .AddCookie(SecurityDefaults.SsoScheme, sso =>
            {
                sso.Cookie.Name = ".DotFoundry.Sso";
                sso.Cookie.HttpOnly = true;
                sso.Cookie.SameSite = SameSiteMode.Lax;
                sso.ExpireTimeSpan = TimeSpan.FromDays(14);
                sso.SlidingExpiration = true;
                sso.LoginPath = SecurityEndpoints.LoginPath;
            })
            // La web como cliente OpenID Connect de primera parte (sin secreto, con PKCE). La configuración del servidor no
            // se descarga: los puntos de entrada son los de la propia web y las claves de firma, las de OpenIddict.
            .AddOpenIdConnect(SecurityDefaults.OidcScheme, oidc =>
            {
                oidc.ClientId = FirstPartyClient.ClientId;
                oidc.ResponseType = OpenIdConnectResponseType.Code;
                // El código vuelve en la dirección y no en un formulario que se envía solo: la página de form_post de
                // OpenIddict lleva un script en línea, que la política de contenido bloquea (03/12/2026, auditoría S-09).
                oidc.ResponseMode = OpenIdConnectResponseMode.Query;
                oidc.UsePkce = true;
                oidc.CallbackPath = FirstPartyClient.CallbackPath;
                oidc.SignedOutCallbackPath = FirstPartyClient.SignedOutCallbackPath;
                oidc.SignInScheme = IdentityConstants.ApplicationScheme;
                oidc.Scope.Clear();
                foreach (var scope in SecurityDefaults.UserScopes) oidc.Scope.Add(scope);
                oidc.GetClaimsFromUserInfoEndpoint = false;
                oidc.MapInboundClaims = false;
                oidc.SaveTokens = false;
                oidc.Configuration = new OpenIdConnectConfiguration();
                oidc.TokenValidationParameters.NameClaimType = OpenIddict.Abstractions.OpenIddictConstants.Claims.Name;
                oidc.TokenValidationParameters.RoleClaimType = OpenIddict.Abstractions.OpenIddictConstants.Claims.Role;
                oidc.Events = new OpenIdConnectEvents
                {
                    OnRedirectToIdentityProvider = context =>
                    {
                        context.ProtocolMessage.IssuerAddress = BaseUrl(context.Request) + SecurityEndpoints.AuthorizePath;
                        return Task.CompletedTask;
                    },
                    OnAuthorizationCodeReceived = async context =>
                    {
                        var loopback = context.HttpContext.RequestServices.GetRequiredService<LoopbackTokenClient>();
                        context.HandleCodeRedemption(await loopback.RedeemAsync(context.HttpContext, context.TokenEndpointRequest!, context.HttpContext.RequestAborted));
                    },
                    OnTokenValidated = async context =>
                    {
                        // La sesión de la web es la de Identity (con su sello de seguridad), no los claims del token.
                        var users = context.HttpContext.RequestServices.GetRequiredService<UserManager<AppUser>>();
                        var signIn = context.HttpContext.RequestServices.GetRequiredService<SignInManager<AppUser>>();
                        var user = await users.FindByIdAsync(context.Principal?.FindFirstValue(OpenIddict.Abstractions.OpenIddictConstants.Claims.Subject) ?? "");
                        if (user is null || await users.IsLockedOutAsync(user))
                        {
                            context.Fail("The user cannot sign in.");
                            return;
                        }
                        context.Principal = await signIn.CreateUserPrincipalAsync(user);
                        var sso = await context.HttpContext.AuthenticateAsync(SecurityDefaults.SsoScheme);
                        context.Properties!.IsPersistent = sso.Properties?.IsPersistent == true;
                    },
                    OnRemoteFailure = context =>
                    {
                        context.Response.Redirect(SecurityEndpoints.LoginPath + "?failed=1");
                        context.HandleResponse();
                        return Task.CompletedTask;
                    },
                };
            });
        // Las claves con las que se validan los id_token de la web son las de firma del propio servidor, y el emisor, la
        // dirección pública por la que se entró (la misma que pone OpenIddict).
        services.AddOptions<OpenIdConnectOptions>(SecurityDefaults.OidcScheme)
            .Configure<IOptionsMonitor<OpenIddictServerOptions>, IHttpContextAccessor>((oidc, server, http) =>
            {
                oidc.TokenValidationParameters.IssuerSigningKeyResolver = (_, _, _, _) => server.CurrentValue.SigningCredentials.Select(c => c.Key);
                oidc.TokenValidationParameters.IssuerValidator = (issuer, _, _) =>
                    http.HttpContext is { } context && string.Equals(issuer, BaseUrl(context.Request) + "/", StringComparison.Ordinal)
                        ? issuer
                        : throw new SecurityTokenInvalidIssuerException($"Unexpected issuer '{issuer}'.");
            });
        services.AddSingleton<LoopbackTokenClient>();
        // Modo Oidc (26/11/2026): el mismo esquema, contra el proveedor configurado en lugar del OpenIddict propio.
        if (identity.Mode == IdentityMode.Oidc)
        {
            services.AddSingleton<IConfigureOptions<OpenIdConnectOptions>, OidcSignIn>();
            services.AddSingleton<IPostConfigureOptions<OpenIdConnectOptions>, OidcProviderConfiguration>();
        }

        services.AddOpenIddict()
            .AddCore(core =>
            {
                core.UseEntityFrameworkCore().UseDbContext<SecurityDbContext>().ReplaceDefaultEntities<Guid>();
                core.ReplaceApplicationManager(typeof(DotFoundryApplicationManager<>));
            })
            .AddServer(server =>
            {
                // Con DotFoundry:PublicUrl el emisor es fijo (03/12/2026, auditoría S-05); sin ella, el de la petición.
                if (DotFoundry.Runtime.PublicAddress.From(builder.Configuration) is { } publicUrl)
                    server.SetIssuer(publicUrl);
                // Clientes de la API: solo client_credentials (Shiruka, 10/10/2026). La web: código con PKCE contra sí
                // misma (punto 11 del plan SaaS, 15/10/2026). Los tokens de acceso son JWT firmados, sin cifrar, para que
                // un servicio externo los valide con el JWKS de /.well-known/openid-configuration.
                server.SetAuthorizationEndpointUris(SecurityEndpoints.AuthorizePath)
                    .SetTokenEndpointUris(SecurityEndpoints.TokenPath)
                    .SetEndSessionEndpointUris(SecurityEndpoints.EndSessionPath)
                    .SetUserInfoEndpointUris(SecurityEndpoints.UserInfoPath);
                server.AllowClientCredentialsFlow();
                server.AllowAuthorizationCodeFlow().RequireProofKeyForCodeExchange();
                // PKCE solo con S256: «plain» no protege si alguien ve la petición de autorización.
                server.Configure(options => options.CodeChallengeMethods.Remove(OpenIddict.Abstractions.OpenIddictConstants.CodeChallengeMethods.Plain));
                server.RegisterScopes(SecurityDefaults.ApiScope, OpenIddict.Abstractions.OpenIddictConstants.Scopes.Profile,
                    OpenIddict.Abstractions.OpenIddictConstants.Scopes.Email, OpenIddict.Abstractions.OpenIddictConstants.Scopes.Roles);
                server.DisableAccessTokenEncryption();
                // Diez minutos (auditoría S-13, 03/12/2026): un cliente borrado o con el secreto regenerado deja de valer enseguida.
                server.SetAccessTokenLifetime(TimeSpan.FromMinutes(10));
                if (!string.IsNullOrWhiteSpace(keysPath))
                    server.AddEncryptionCertificate(SecurityCertificates.Encryption(keysPath)).AddSigningCertificate(SecurityCertificates.Signing(keysPath));
                else
                    server.AddDevelopmentEncryptionCertificate().AddDevelopmentSigningCertificate();
                var aspnet = server.UseAspNetCore()
                    .EnableAuthorizationEndpointPassthrough()
                    .EnableTokenEndpointPassthrough()
                    .EnableEndSessionEndpointPassthrough()
                    .EnableUserInfoEndpointPassthrough();
                if (builder.Environment.IsDevelopment())
                    aspnet.DisableTransportSecurityRequirement();
            })
            .AddValidation(validation =>
            {
                validation.UseLocalServer();
                validation.UseAspNetCore();
            });

        services.AddAuthorizationBuilder()
            // Solo la cookie: así una petición sin sesión (el panel de trabajos) se redirige a iniciar sesión en vez de recibir 401.
            .AddPolicy(SecurityDefaults.AdministratorPolicy, policy => policy
                .AddAuthenticationSchemes(IdentityConstants.ApplicationScheme)
                .RequireRole(SecurityDefaults.StaffRoles))
            // Un token de un cliente M2M: los de las personas (la web) no abren la API (Shiruka, 10/10/2026).
            .AddPolicy(SecurityDefaults.ApiPolicy, policy => policy
                .AddAuthenticationSchemes(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser()
                .RequireClaim(SecurityDefaults.ClientIdClaim)
                .AddRequirements(new ActiveApiClientRequirement()));
        services.AddSingleton<ActiveApiClients>();
        services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, ActiveApiClientHandler>();
        services.AddCascadingAuthenticationState();
        // Un circuito abierto se contrasta cada minuto con la base de datos (03/12/2026, auditoría S-03).
        services.AddScoped<Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider, RevalidatingIdentityStateProvider>();
        services.AddHttpContextAccessor();
        services.AddMemoryCache();

        services.RemoveAll<ICurrentUser>();
        services.AddScoped<EmbeddedPrincipal>();
        services.AddScoped<ICurrentUser, PrincipalCurrentUser>();
        services.AddScoped<IPermissions, PrincipalPermissions>();
        // Identidad externa (24/11/2026): con el Hub, la pertenencia al entorno y los asientos salen de los claims que pone el
        // proveedor. En modo Oidc (26/11/2026) la pertenencia es la de los miembros locales, como en Local: si el proveedor da
        // las organizaciones, se copian a los miembros al iniciar sesión.
        services.RemoveAll<DotFoundry.Runtime.Licensing.IEnvironmentMembership>();
        if (identity.ExternalSeats)
        {
            services.AddSingleton<DotFoundry.Runtime.Licensing.IEnvironmentMembership, ClaimEnvironmentMembership>();
            services.RemoveAll<DotFoundry.Runtime.Licensing.ISeatLicenses>();
            services.AddScoped<DotFoundry.Runtime.Licensing.ISeatLicenses, ClaimSeatLicenses>();
        }
        else
            // Modos Local y Oidc (26/11/2026): la pertenencia sale de los miembros de cada organización.
            services.AddSingleton<DotFoundry.Runtime.Licensing.IEnvironmentMembership, OrganizationEnvironmentMembership>();
        services.AddScoped<DotFoundry.Runtime.Security.IUserImpersonation, UserImpersonation>();
        // Las acciones de página pasan por los permisos RBAC en vez del «todo permitido» del runtime.
        services.RemoveAll<IPageActionAuthorizer>();
        services.AddScoped<IPageActionAuthorizer, PermissionActionAuthorizer>();
        // El centro de administración (26/11/2026): superadministradores, técnicos y propietarios de organización.
        services.RemoveAll<IAdminCenterAccess>();
        services.AddScoped<IAdminCenterAccess, PlatformAdminCenterAccess>();
        services.AddSingleton<PermissionCache>();
        // Roles por organización y por entorno, y el SUPER por defecto de los propietarios en los entornos nuevos.
        services.AddSingleton<RoleAssignments>();
        services.AddSingleton<IEnvironmentLifecycleEvents, SecurityLifecycleEvents>();
        // Los conjuntos de permisos declarados en código llegan a la tabla al instalar o actualizar cada extensión.
        services.RemoveAll<DotFoundry.Runtime.Security.IPermissionSetSync>();
        services.AddSingleton<DotFoundry.Runtime.Security.IPermissionSetSync, PermissionSetSync>();
        services.AddSingleton<LoginTickets>();
        // Contraseñas provisionales, verificación en dos pasos y límite de intentos por dirección (03/12/2026, auditoría S-04).
        services.AddScoped<AccountSecurity>();
        services.AddSingleton<LoginThrottle>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<PermissionSetService>();
        services.AddScoped<RoleService>();
        services.AddScoped<UserService>();
        services.AddScoped<ExternalUsers>();
        services.AddScoped<IUserDirectory, UserDirectory>();
        services.AddScoped<ApiClientService>();
        // Usuarios, roles, conjuntos de permisos, clientes de la API y «My settings» son páginas de la extensión de sistema
        // dotfoundry.security (15/10/2026), sobre tablas virtuales que leen y escriben por estos servicios.
        if (services.FirstOrDefault(d => d.ServiceType == typeof(PlatformOptions))?.ImplementationInstance is PlatformOptions platform
            && !platform.SystemExtensions.Contains(typeof(Platform.SecurityExtension).Assembly))
            platform.SystemExtensions.Add(typeof(Platform.SecurityExtension).Assembly);
        services.AddScoped<Platform.SecurityHere>();
        services.AddTableSource<Platform.PlatformUser, Platform.PlatformUserSource>();
        services.AddTableSource<Platform.OrganizationMember, Platform.OrganizationMemberSource>();
        services.AddTableSource<Platform.CenterUser, Platform.CenterUserSource>();
        services.AddTableSource<Platform.CenterUserRole, Platform.CenterUserRoleSource>();
        services.AddTableSource<Platform.PlatformUserRole, Platform.PlatformUserRoleSource>();
        services.AddTableSource<Platform.PlatformRole, Platform.PlatformRoleSource>();
        services.AddTableSource<Platform.PlatformRolePermissionSet, Platform.PlatformRolePermissionSetSource>();
        services.AddTableSource<Platform.PlatformPermissionSet, Platform.PlatformPermissionSetSource>();
        services.AddTableSource<Platform.PlatformPermissionEntry, Platform.PlatformPermissionEntrySource>();
        services.AddTableSource<Platform.PlatformObject, Platform.PlatformObjectSource>();
        services.AddTableSource<Platform.PlatformApiClient, Platform.PlatformApiClientSource>();
        services.AddTableSource<Platform.PlatformApiClientRole, Platform.PlatformApiClientRoleSource>();
        services.AddTableSource<Platform.PlatformLanguage, Platform.PlatformLanguageSource>();
        services.AddTableSource<Platform.PlatformRegion, Platform.PlatformRegionSource>();
        services.AddTableSource<Platform.UserSettings, Platform.UserSettingsSource>();
        // Primero de todos los servicios de arranque: el arranque de los entornos sincroniza los conjuntos de permisos
        // de las extensiones, y en una base nueva el esquema de seguridad tiene que existir ya (15/10/2026).
        services.Insert(0, ServiceDescriptor.Singleton<IHostedService, SecurityBootstrap>());
        return builder;
    }

    /// <summary>La dirección pública de la web en esta petición (esquema, host y base), sin barra final.</summary>
    internal static string BaseUrl(HttpRequest request) => $"{request.Scheme}://{request.Host}{request.PathBase}";

    /// <summary>Autenticación y autorización en el pipeline; va antes de <c>UseAntiforgery</c> y de los endpoints.</summary>
    public static IApplicationBuilder UseDotFoundrySecurity(this IApplicationBuilder app)
    {
        app.UseAuthentication();
        app.UseAuthorization();
        return app;
    }
}
