using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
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
    /// Registers platform security: local users with ASP.NET Core Identity on PostgreSQL, OpenIddict as the OpenID
    /// Connect server (the web app signs in through <c>/connect/authorize</c> with code and PKCE and its session is the
    /// Identity cookie; API clients are machine-to-machine with client credentials; tokens are signed JWTs), RBAC
    /// permissions (<see cref="IPermissions"/>), the current user (<see cref="ICurrentUser"/>) and, if a keys folder is
    /// set, persistent Data Protection. Call it after <c>AddDotFoundryPlatform</c>.
    /// </summary>
    public static IHostApplicationBuilder AddDotFoundrySecurity(this IHostApplicationBuilder builder, string connectionStringName = "dotfoundry")
    {
        var services = builder.Services;
        var configuration = builder.Configuration;
        var connectionString = configuration.GetConnectionString(connectionStringName)
            ?? throw new InvalidOperationException($"Connection string '{connectionStringName}' is missing.");

        // Where people come from. Read before anything else: it changes how sign-in works.
        var identity = new PlatformIdentityOptions();
        configuration.GetSection(PlatformIdentityOptions.Section).Bind(identity);
        if (identity.Mode == IdentityMode.Oidc)
            OidcSignIn.Validate(identity.Oidc, builder.Environment.IsDevelopment());
        services.AddSingleton(identity);

        AddOptions(services, configuration);
        var keysPath = Environment.GetEnvironmentVariable("DOTFOUNDRY_KEYS_PATH") ?? configuration[$"{SecurityOptions.Section}:KeysPath"];
        AddKeys(services, configuration, keysPath);
        AddUsers(services, connectionString);
        AddWebSignIn(services, identity);
        AddTokenServer(services, configuration, builder.Environment, keysPath);
        AddPolicies(services);
        AddPlatformHooks(services);
        AddAccounts(services);
        AddSecurityPages(services);
        // First of all hosted services: environment startup syncs the extensions' permission sets, and on a new
        // database the security schema must already exist.
        services.Insert(0, ServiceDescriptor.Singleton<IHostedService, SecurityBootstrap>());
        return builder;
    }

    private static void AddOptions(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<SecurityOptions>().Bind(configuration.GetSection(SecurityOptions.Section)).PostConfigure(options =>
        {
            // Short environment variables for Coolify, in addition to the Security configuration section.
            options.KeysPath = Environment.GetEnvironmentVariable("DOTFOUNDRY_KEYS_PATH") ?? options.KeysPath;
            options.Admin.Email = Environment.GetEnvironmentVariable("DOTFOUNDRY_ADMIN_EMAIL") ?? options.Admin.Email;
            options.Admin.Password = Environment.GetEnvironmentVariable("DOTFOUNDRY_ADMIN_PASSWORD") ?? options.Admin.Password;
            options.Admin.Name = Environment.GetEnvironmentVariable("DOTFOUNDRY_ADMIN_NAME") ?? options.Admin.Name;
            options.Admin.Subject = Environment.GetEnvironmentVariable("DOTFOUNDRY_ADMIN_SUBJECT") ?? options.Admin.Subject;
        });
    }

    private static void AddKeys(IServiceCollection services, IConfiguration configuration, string? keysPath)
    {
        var dataProtection = services.AddDataProtection().SetApplicationName("DotFoundry");
        if (!string.IsNullOrWhiteSpace(keysPath))
        {
            Directory.CreateDirectory(keysPath);
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysPath));
        }
        // An environment's container reads the keys the main instance writes (its volume is read-only there).
        if (!string.IsNullOrWhiteSpace(configuration["DotFoundry:Hosting:Environment"]))
            dataProtection.DisableAutomaticKeyGeneration();
    }

    /// <summary>The security schema, ASP.NET Core Identity over it and the web session cookie.</summary>
    private static void AddUsers(IServiceCollection services, string connectionString)
    {
        services.AddDbContext<SecurityDbContext>(options =>
        {
            options.UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__migrations", SecurityDefaults.Schema));
            options.UseOpenIddict<Guid>();
        });

        services.AddIdentity<AppUser, AppRole>(options =>
            {
                options.User.RequireUniqueEmail = true;
                // At least twelve characters: length is what protects most; no uppercase or symbol rules, which only
                // lead to predictable passwords.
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
            .AddDefaultTokenProviders()
            .AddTokenProvider<WelcomeTokenProvider>(WelcomeTokenProvider.ProviderName);
        // Password reset links: short-lived; the welcome link of a new user has its own provider with a longer life.
        services.Configure<DataProtectionTokenProviderOptions>(options => options.TokenLifespan = AccountRecovery.MaxResetLifetime);
        services.AddSingleton<SignInSettingsService>();
        services.ConfigureApplicationCookie(cookie =>
        {
            // Without a web session, sign in through OpenID Connect against our own server (which, without its own
            // session, shows the sign-in screen).
            cookie.LoginPath = SecurityEndpoints.ChallengePath;
            cookie.AccessDeniedPath = "/account/denied";
            cookie.ExpireTimeSpan = TimeSpan.FromDays(14);
            cookie.SlidingExpiration = true;
            // An API or OpenIddict call without a session gets 401, not a redirect to the sign-in screen.
            cookie.Events.OnRedirectToLogin = context =>
            {
                if (context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments("/connect/token"))
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                else
                    context.Response.Redirect(context.RedirectUri);
                return Task.CompletedTask;
            };
        });
        // Every five minutes the cookie is checked against the security stamp: a lockout or a role change takes effect
        // within that time.
        services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.FromMinutes(5));
    }

    private static void AddWebSignIn(IServiceCollection services, PlatformIdentityOptions identity)
    {
        services.AddAuthentication()
            // NuGet only sends user name and password: the symbol feed takes an M2M client's id and secret that way.
            .AddScheme<AuthenticationSchemeOptions, ClientBasicAuthenticationHandler>(SecurityDefaults.ClientBasicScheme, null)
            // dotnet dotfoundry publish: a super administrator's developer token for one sandbox.
            .AddScheme<AuthenticationSchemeOptions, DeveloperTokenAuthenticationHandler>(SecurityDefaults.DeveloperTokenScheme, null)
            // The identity server session: who identified on the sign-in screen.
            .AddCookie(SecurityDefaults.SsoScheme, sso =>
            {
                sso.Cookie.Name = ".DotFoundry.Sso";
                sso.Cookie.HttpOnly = true;
                sso.Cookie.SameSite = SameSiteMode.Lax;
                sso.ExpireTimeSpan = TimeSpan.FromDays(14);
                sso.SlidingExpiration = true;
                sso.LoginPath = SecurityEndpoints.LoginPath;
            })
            // The web app as a first-party OpenID Connect client (no secret, with PKCE). The server configuration is not
            // downloaded: the endpoints are the web app's own and the signing keys are OpenIddict's.
            .AddOpenIdConnect(SecurityDefaults.OidcScheme, oidc =>
            {
                oidc.ClientId = FirstPartyClient.ClientId;
                oidc.ResponseType = OpenIdConnectResponseType.Code;
                // The code comes back in the URL, not in a self-submitting form: OpenIddict's form_post page has an
                // inline script that the content security policy blocks.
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
                        // The web session is Identity's (with its security stamp), not the token's claims.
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
        // The keys that validate the web app's id_tokens are the server's own signing keys, and the issuer is the
        // public address the request came in through (the same one OpenIddict uses).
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
        // Oidc mode: the same scheme, against the configured provider instead of our own OpenIddict.
        if (identity.Mode == IdentityMode.Oidc)
        {
            services.AddSingleton<IConfigureOptions<OpenIdConnectOptions>, OidcSignIn>();
            services.AddSingleton<IPostConfigureOptions<OpenIdConnectOptions>, OidcProviderConfiguration>();
        }
    }

    private static void AddTokenServer(IServiceCollection services, IConfiguration configuration, IHostEnvironment environment, string? keysPath)
    {
        services.AddOpenIddict()
            .AddCore(core =>
            {
                core.UseEntityFrameworkCore().UseDbContext<SecurityDbContext>().ReplaceDefaultEntities<Guid>();
                core.ReplaceApplicationManager(typeof(DotFoundryApplicationManager<>));
            })
            .AddServer(server =>
            {
                // With DotFoundry:PublicUrl the issuer is fixed; without it, the request's.
                if (DotFoundry.Runtime.PublicAddress.From(configuration) is { } publicUrl)
                    server.SetIssuer(publicUrl);
                // API clients: client_credentials only. The web app: code with PKCE against itself. Access tokens are
                // signed, unencrypted JWTs so an external service can validate them with the JWKS from
                // /.well-known/openid-configuration.
                server.SetAuthorizationEndpointUris(SecurityEndpoints.AuthorizePath)
                    .SetTokenEndpointUris(SecurityEndpoints.TokenPath)
                    .SetEndSessionEndpointUris(SecurityEndpoints.EndSessionPath)
                    .SetUserInfoEndpointUris(SecurityEndpoints.UserInfoPath);
                server.AllowClientCredentialsFlow();
                server.AllowAuthorizationCodeFlow().RequireProofKeyForCodeExchange();
                // PKCE with S256 only: "plain" does not protect if someone sees the authorization request.
                server.Configure(options => options.CodeChallengeMethods.Remove(OpenIddict.Abstractions.OpenIddictConstants.CodeChallengeMethods.Plain));
                server.RegisterScopes(SecurityDefaults.ApiScope, OpenIddict.Abstractions.OpenIddictConstants.Scopes.Profile,
                    OpenIddict.Abstractions.OpenIddictConstants.Scopes.Email, OpenIddict.Abstractions.OpenIddictConstants.Scopes.Roles);
                server.DisableAccessTokenEncryption();
                // Ten minutes: a deleted client or one with a regenerated secret stops working quickly.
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
                if (environment.IsDevelopment())
                    aspnet.DisableTransportSecurityRequirement();
            })
            .AddValidation(validation =>
            {
                validation.UseLocalServer();
                validation.UseAspNetCore();
            });
    }

    private static void AddPolicies(IServiceCollection services)
    {
        services.AddAuthorizationBuilder()
            // Cookie only, so a request without a session (the jobs dashboard) is redirected to sign-in instead of
            // getting 401.
            .AddPolicy(SecurityDefaults.AdministratorPolicy, policy => policy
                .AddAuthenticationSchemes(IdentityConstants.ApplicationScheme)
                .RequireRole(SecurityDefaults.StaffRoles))
            // An M2M client token: people's tokens (the web app) do not open the API.
            .AddPolicy(SecurityDefaults.ApiPolicy, policy => policy
                .AddAuthenticationSchemes(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser()
                .RequireClaim(SecurityDefaults.ClientIdClaim)
                .AddRequirements(new ActiveApiClientRequirement()))
            .AddPolicy(SecurityDefaults.SymbolFeedPolicy, policy => policy
                .AddAuthenticationSchemes(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme, SecurityDefaults.ClientBasicScheme)
                .RequireAuthenticatedUser()
                .RequireClaim(SecurityDefaults.ClientIdClaim)
                .AddRequirements(new ActiveApiClientRequirement()))
            .AddPolicy(SecurityDefaults.DeveloperPolicy, policy => policy
                .AddAuthenticationSchemes(SecurityDefaults.DeveloperTokenScheme)
                .RequireAuthenticatedUser()
                .RequireClaim(DotFoundry.Runtime.Extensions.Development.DeveloperTokens.TokenClaim)
                .RequireRole(SecurityDefaults.AdministratorRole));
        services.AddSingleton<ActiveApiClients>();
        services.AddScoped<ApiClientCredentialMatch>();
        services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, ActiveApiClientHandler>();
        services.AddCascadingAuthenticationState();
        // An open circuit is revalidated against the database every minute.
        services.AddScoped<Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider, RevalidatingIdentityStateProvider>();
        services.AddHttpContextAccessor();
        services.AddMemoryCache();
    }

    /// <summary>What the runtime leaves open: the current user, permissions, membership and access to the admin center.</summary>
    private static void AddPlatformHooks(IServiceCollection services)
    {
        services.RemoveAll<ICurrentUser>();
        services.AddScoped<EmbeddedPrincipal>();
        services.AddScoped<ICurrentUser, PrincipalCurrentUser>();
        services.AddScoped<IPermissions, PrincipalPermissions>();
        // Membership comes from each organization's members; in Oidc mode with an organizations claim, the provider's
        // organizations are copied to the members at sign-in.
        services.RemoveAll<IEnvironmentMembership>();
        services.AddSingleton<IEnvironmentMembership, OrganizationEnvironmentMembership>();
        services.AddScoped<DotFoundry.Runtime.Security.IUserImpersonation, UserImpersonation>();
        // Page actions go through RBAC permissions instead of the runtime's allow-all.
        services.RemoveAll<IPageActionAuthorizer>();
        services.AddScoped<IPageActionAuthorizer, PermissionActionAuthorizer>();
        // The admin center: super administrators, technicians and organization owners.
        services.RemoveAll<IAdminCenterAccess>();
        services.AddScoped<IAdminCenterAccess, PlatformAdminCenterAccess>();
        services.AddHostedService<SecurityRegistrationCheck>();
        services.AddSingleton<PermissionCache>();
        // Per-organization and per-environment roles, and the owners' default SUPER in new environments.
        services.AddSingleton<RoleAssignments>();
        services.AddSingleton<IEnvironmentLifecycleEvents, SecurityLifecycleEvents>();
        // Permission sets declared in code reach the table when each extension is installed or upgraded.
        services.RemoveAll<DotFoundry.Runtime.Security.IPermissionSetSync>();
        services.AddSingleton<DotFoundry.Runtime.Security.IPermissionSetSync, PermissionSetSync>();
        services.AddSingleton<LoginTickets>();
    }

    private static void AddAccounts(IServiceCollection services)
    {
        // Temporary passwords, two-step verification and per-address attempt limit.
        services.AddScoped<AccountSecurity>();
        services.AddSingleton<LoginThrottle>();
        services.AddSingleton<CredentialThrottle>();
        // Forgotten passwords and welcome links, sent through the instance email.
        services.AddSingleton<RecoveryThrottle>();
        services.AddScoped<AccountRecovery>();
        foreach (var template in AccountEmails.Templates())
            services.AddSingleton(template);
        services.Configure<IdentityPasskeyOptions>(AccountPasskeys.Configure);
        services.TryAddScoped<IPasskeyHandler<AppUser>, PasskeyHandler<AppUser>>();
        services.AddScoped<AccountPasskeys>();
        services.AddSingleton(AccountPasskeys.Template());
        services.AddSingleton(DeveloperTokenEmails.Template());
        services.AddSingleton<DotFoundry.Runtime.Extensions.Development.IDeveloperTokenEvents, DeveloperTokenEmails>();
        services.AddSingleton(ApiCredentialExpiryNotices.Template());
        services.AddTransient<ApiCredentialExpiryNotices>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<PermissionSetService>();
        services.AddScoped<RoleService>();
        services.AddScoped<UserService>();
        services.AddScoped<ExternalUsers>();
        services.AddScoped<IUserDirectory, UserDirectory>();
        services.AddScoped<ApiClientService>();
    }

    private static void AddSecurityPages(IServiceCollection services)
    {
        // Users, roles, permission sets, API clients and "My settings" are pages of the dotfoundry.security system
        // extension, on virtual tables that read and write through these services.
        if (services.FirstOrDefault(d => d.ServiceType == typeof(PlatformOptions))?.ImplementationInstance is PlatformOptions platform
            && !platform.SystemExtensions.Contains(typeof(Platform.SecurityExtension).Assembly))
            platform.SystemExtensions.Add(typeof(Platform.SecurityExtension).Assembly);
        services.AddScoped<Platform.SecurityHere>();
        services.AddTableSource<Platform.PlatformUser, Platform.PlatformUserSource>();
        services.AddTableSource<Platform.PlatformSignInSettings, Platform.PlatformSignInSettingsSource>();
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
        services.AddTableSource<Platform.PlatformApiClientCredential, Platform.PlatformApiClientCredentialSource>();
        services.AddTableSource<Platform.PlatformLanguage, Platform.PlatformLanguageSource>();
        services.AddTableSource<Platform.PlatformRegion, Platform.PlatformRegionSource>();
        services.AddTableSource<Platform.UserSettings, Platform.UserSettingsSource>();
        services.AddTableSource<Platform.MyPasskey, Platform.MyPasskeySource>();
    }

    /// <summary>
    /// The web app's public address for this request (scheme, host and base path), without a trailing slash.
    /// </summary>
    internal static string BaseUrl(HttpRequest request) => $"{request.Scheme}://{request.Host}{request.PathBase}";

    /// <summary>
    /// Authentication and authorization in the pipeline; goes before <c>UseAntiforgery</c> and the endpoints.
    /// </summary>
    public static IApplicationBuilder UseDotFoundrySecurity(this IApplicationBuilder app)
    {
        // Development without DotFoundry:PublicUrl: links in system emails use the address requests arrive at.
        if (app.ApplicationServices.GetService<DotFoundry.Runtime.Email.SystemEmailService>() is { } emails)
            app.Use((http, next) =>
            {
                if (emails.BaseAddress is null && http.Request.Host.HasValue)
                    emails.Seen(new Uri($"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}/"));
                return next(http);
            });
        app.UseDotFoundryCredentialThrottle();
        app.UseAuthentication();
        app.UseAuthorization();
        return app;
    }
}
