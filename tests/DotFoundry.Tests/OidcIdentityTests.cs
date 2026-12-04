using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.ControlPlane;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Licensing;
using DotFoundry.Security;
using DotFoundry.Security.Model;
using DotFoundry.Security.Services;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// El modo de identidad Oidc (26/11/2026): cualquier proveedor OpenID Connect configurado en <c>DotFoundry:Identity:Oidc</c>,
/// con usuarios sombra comunes con el Hub (<see cref="ExternalUsers"/>), organizaciones locales u opcionalmente por claim,
/// y sin licencias.
/// </summary>
public class OidcIdentityTests
{
    [Fact]
    public void Each_mode_says_what_comes_from_the_provider()
    {
        var local = new PlatformIdentityOptions();
        Assert.False(local.ExternalSignIn);
        Assert.False(local.ExternalOrganizations);
        Assert.False(local.ExternalSeats);

        var hub = new PlatformIdentityOptions { Mode = IdentityMode.Hub };
        Assert.True(hub.ExternalSignIn && hub.ExternalOrganizations && hub.ExternalSeats);

        var oidc = new PlatformIdentityOptions { Mode = IdentityMode.Oidc };
        Assert.True(oidc.ExternalSignIn);
        Assert.False(oidc.ExternalOrganizations);
        Assert.False(oidc.ExternalSeats);
        Assert.Equal(OidcIdentityOptions.DefaultDisplayName, oidc.ProviderName);
        oidc.Oidc.Claims.Organizations = "groups";
        oidc.Oidc.DisplayName = "Keycloak";
        Assert.True(oidc.ExternalOrganizations);
        Assert.Equal("Keycloak", oidc.ProviderName);
    }

    [Fact]
    public void The_configuration_needs_an_https_authority_and_a_client_id()
    {
        var missing = Assert.Throws<InvalidOperationException>(() => OidcSignIn.Validate(new OidcIdentityOptions(), development: false));
        Assert.Contains(IdentityErrors.OidcMisconfigured, missing.Message);
        Assert.Contains("Authority", missing.Message);
        Assert.Contains("ClientId", missing.Message);

        var http = new OidcIdentityOptions { Authority = "http://keycloak.local/realms/dotfoundry", ClientId = "web" };
        Assert.Contains(IdentityErrors.OidcMisconfigured, Assert.Throws<InvalidOperationException>(() => OidcSignIn.Validate(http, development: false)).Message);
        OidcSignIn.Validate(http, development: true);
        OidcSignIn.Validate(new OidcIdentityOptions { Authority = "https://accounts.google.com", ClientId = "web" }, development: false);
    }

    [Fact]
    public void The_person_and_the_organizations_come_from_the_configured_claims()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("oid", "0f6c"), new Claim("preferred_username", "ana@contoso.com"), new Claim("name", "Ana"),
            new Claim("groups", "contoso|owner"), new Claim("groups", "8a3e1c52-4d1f-4b7e-9d7a-2a8f9e0b6c11"), new Claim("groups", " "),
        ], "test"));
        var options = new OidcIdentityOptions { Claims = { Subject = "oid", Email = "preferred_username" } };

        var person = OidcSignIn.Person(principal, options);
        Assert.Equal(new ExternalPerson("0f6c", "ana@contoso.com", false, "Ana", false), person);
        Assert.True(OidcSignIn.Person(principal, new OidcIdentityOptions { TrustEmail = true, Claims = { Subject = "oid", Email = "preferred_username" } }).EmailVerified);
        Assert.Null(OidcSignIn.Memberships(principal, options));

        options.Claims.Organizations = "groups";
        Assert.Equal([new ExternalMembership("contoso", "owner"), new ExternalMembership("8a3e1c52-4d1f-4b7e-9d7a-2a8f9e0b6c11", null)],
            OidcSignIn.Memberships(principal, options));
        Assert.False(OidcSignIn.LinkOptions(options).CreateUsers);
        Assert.True(OidcSignIn.LinkOptions(new OidcIdentityOptions { NewUsers = OidcNewUsers.Create }).CreateUsers);
    }

    [Theory]
    [InlineData("ana@contoso.com", true)]
    [InlineData("ana@CONTOSO.com", true)]
    [InlineData("ana@fabrikam.com", false)]
    [InlineData("ana", false)]
    [InlineData(null, false)]
    public void Only_the_allowed_domains_enter(string? email, bool allowed)
    {
        Assert.Equal(allowed, ExternalUsers.DomainAllowed(email, ["contoso.com", "@northwind.com"]));
        Assert.True(ExternalUsers.DomainAllowed(email, []));
    }

    [Fact]
    public async Task The_oidc_mode_reconfigures_the_web_scheme_against_the_provider_and_keeps_local_membership()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DotFoundry:Identity:Mode"] = "Oidc",
            ["DotFoundry:Identity:Oidc:Authority"] = "https://login.example.com/tenant/v2.0/",
            ["DotFoundry:Identity:Oidc:ClientId"] = "dotfoundry-web",
            ["DotFoundry:Identity:Oidc:ClientSecret"] = "secret",
            ["DotFoundry:Identity:Oidc:Scopes:0"] = "profile",
            ["DotFoundry:Identity:Oidc:Scopes:1"] = "email",
            ["DotFoundry:Identity:Oidc:Claims:Name"] = "display_name",
            ["ConnectionStrings:dotfoundry"] = "Host=127.0.0.1;Port=1",
        });
        builder.Services.AddLogging();
        builder.AddDotFoundrySecurity();
        await using var provider = builder.Services.BuildServiceProvider();

        var oidc = provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(SecurityDefaults.OidcScheme);
        Assert.Equal("https://login.example.com/tenant/v2.0", oidc.Authority);
        Assert.Equal("dotfoundry-web", oidc.ClientId);
        Assert.Equal("secret", oidc.ClientSecret);
        Assert.True(oidc.UsePkce);
        Assert.True(oidc.RequireHttpsMetadata);
        Assert.Equal(["openid", "profile", "email"], oidc.Scope);
        Assert.Equal("display_name", oidc.TokenValidationParameters.NameClaimType);
        Assert.Null(oidc.TokenValidationParameters.IssuerSigningKeyResolver);
        Assert.IsType<TolerantProviderConfiguration>(oidc.ConfigurationManager);
        // Sin proveedor que responda, la configuración llega vacía en lugar de tumbar la petición.
        Assert.Null((await oidc.ConfigurationManager!.GetConfigurationAsync(CancellationToken.None)).AuthorizationEndpoint);

        Assert.Equal(typeof(OrganizationEnvironmentMembership), Assert.Single(builder.Services, d => d.ServiceType == typeof(IEnvironmentMembership)).ImplementationType);
        Assert.DoesNotContain(builder.Services, d => d.ServiceType == typeof(ISeatLicenses) && d.ImplementationType == typeof(ClaimSeatLicenses));
        Assert.True(provider.GetRequiredService<PlatformIdentityOptions>().ExternalSignIn);
    }

    [Fact]
    public void The_oidc_mode_without_authority_does_not_start()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DotFoundry:Identity:Mode"] = "Oidc",
            ["ConnectionStrings:dotfoundry"] = "Host=127.0.0.1;Port=1",
        });
        var error = Assert.Throws<InvalidOperationException>(() => builder.AddDotFoundrySecurity());
        Assert.Contains(IdentityErrors.OidcMisconfigured, error.Message);
    }
}

/// <summary>Los usuarios sombra contra la base de datos: enlace por correo, altas, dominios, conflictos y organizaciones por claim.</summary>
public class ExternalUsersTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly FakeTimeProvider Clock = new(new DateTimeOffset(2026, 11, 26, 8, 0, 0, TimeSpan.Zero));

    private ServiceProvider Build() => PlatformServices.Build(pg, Clock, services =>
    {
        services.AddDbContext<SecurityDbContext>(options => options.UseNpgsql(pg.ConnectionString, n => n.MigrationsHistoryTable("__migrations", SecurityDefaults.Schema)).UseOpenIddict<Guid>());
        services.AddIdentityCore<AppUser>(o => o.User.RequireUniqueEmail = true).AddRoles<AppRole>().AddEntityFrameworkStores<SecurityDbContext>();
        services.AddSingleton<PermissionCache>();
        services.AddSingleton<RoleAssignments>();
        services.AddScoped<UserService>();
        services.AddScoped<RoleService>();
        services.AddScoped<ExternalUsers>();
        services.AddHttpContextAccessor();
        services.AddOpenIddict().AddCore(core =>
        {
            core.UseEntityFrameworkCore().UseDbContext<SecurityDbContext>().ReplaceDefaultEntities<Guid>();
            core.ReplaceApplicationManager(typeof(DotFoundryApplicationManager<>));
        });
    });

    [Fact]
    public async Task People_are_linked_by_verified_email_created_only_when_allowed_and_get_the_organizations_of_the_claim()
    {
        pg.SkipIfUnavailable();
        await using var provider = Build();
        var registry = await PlatformServices.StartAsync(provider);
        await using var control = PlatformServices.Session(provider, registry.ControlPlane, company: null);
        var sp = control.ServiceProvider;
        await sp.GetRequiredService<SecurityDbContext>().Database.MigrateAsync();
        await SecurityBootstrap.SeedAsync(sp, new SecurityOptions.AdminOptions(), NullLogger.Instance);
        var contosoId = Guid.NewGuid();
        await sp.GetRequiredService<ControlPlaneService>().SaveCustomerAsync("contoso", "Contoso", null, externalOrganizationId: contosoId, setExternalOrganization: true);
        await sp.GetRequiredService<ControlPlaneService>().SaveCustomerAsync("northwind", "Northwind", null);
        provider.GetRequiredService<LicensingState>().InvalidateCustomers();
        var users = sp.GetRequiredService<UserService>();
        var external = sp.GetRequiredService<ExternalUsers>();
        var members = provider.GetRequiredService<OrganizationMembers>();
        var tag = Guid.NewGuid().ToString("N")[..8];
        string Mail(string name) => $"{name}-{tag}@contoso.com";
        var existing = new ExternalLinkOptions { CreateUsers = false };

        // Un usuario dado de alta en el centro se enlaza por su correo verificado y toma el nombre del proveedor.
        var ana = await users.CreateAsync(Mail("ana"), "ana", null, []);
        var linked = await external.LinkAsync(new ExternalPerson($"sub-ana-{tag}", Mail("ana"), true, "Ana García"), existing);
        Assert.Null(linked.Error);
        Assert.Equal(ana.Id, linked.User!.Id);
        Assert.Equal($"sub-ana-{tag}", (await users.FindAsync(ana.Id))!.ExternalSubject);
        Assert.Equal("Ana García", (await users.FindAsync(ana.Id))!.DisplayName);
        // Después se encuentra por su sub aunque cambie el correo en el proveedor.
        Assert.Equal(ana.Id, (await external.LinkAsync(new ExternalPerson($"sub-ana-{tag}", Mail("ana.garcia"), true, null), existing)).User!.Id);

        // Sin usuario y con NewUsers=Existing, no entra (DF0362); con Create, se crea sin roles y con código.
        Assert.Equal(IdentityErrors.UserNotAllowed, (await external.LinkAsync(new ExternalPerson($"sub-bob-{tag}", Mail("bob"), true, "Bob"), existing)).Error);
        var bob = await external.LinkAsync(new ExternalPerson($"sub-bob-{tag}", Mail("bob"), true, "Bob"), new ExternalLinkOptions(),
            [new ExternalMembership(contosoId.ToString(), "owner"), new ExternalMembership("northwind", null), new ExternalMembership("unknown", "owner")]);
        Assert.NotNull(bob.User);
        Assert.False(string.IsNullOrEmpty(bob.User!.UserCode));
        Assert.Equal([("contoso", OrganizationRole.Owner, MemberSource.External), ("northwind", OrganizationRole.Member, MemberSource.External)],
            members.OrganizationsOf(bob.User.Id).Select(m => (m.CustomerCode, m.Role, m.Source)).OrderBy(m => m.CustomerCode));
        // El proveedor manda: lo que deja de dar se quita; lo dado de alta en el centro se queda.
        await members.SaveAsync("northwind", ana.Id, OrganizationRole.Member, MemberSource.Local);
        await external.LinkAsync(new ExternalPerson($"sub-ana-{tag}", Mail("ana"), true, null), existing, []);
        Assert.Equal(["northwind"], members.OrganizationsOf(ana.Id).Select(m => m.CustomerCode));
        await external.LinkAsync(new ExternalPerson($"sub-bob-{tag}", Mail("bob"), true, null), existing, [new ExternalMembership("northwind", null)]);
        Assert.Equal(["northwind"], members.OrganizationsOf(bob.User.Id).Select(m => m.CustomerCode));

        // Solo los dominios permitidos.
        var domains = new ExternalLinkOptions { AllowedEmailDomains = ["fabrikam.com"] };
        Assert.Equal(IdentityErrors.UserNotAllowed, (await external.LinkAsync(new ExternalPerson($"sub-carol-{tag}", Mail("carol"), true, null), domains)).Error);

        // El correo de Ana con otro sub, o un correo sin verificar de alguien que ya existe, no se enlazan (DF0363).
        Assert.Equal(IdentityErrors.SubjectConflict, (await external.LinkAsync(new ExternalPerson($"sub-other-{tag}", Mail("ana"), true, null), new ExternalLinkOptions())).Error);
        await users.CreateAsync(Mail("dave"), "Dave", null, []);
        Assert.Equal(IdentityErrors.SubjectConflict, (await external.LinkAsync(new ExternalPerson($"sub-dave-{tag}", Mail("dave"), false, null), new ExternalLinkOptions())).Error);
        Assert.Equal(IdentityErrors.SubjectConflict, (await external.LinkAsync(new ExternalPerson(null, Mail("eve"), true, null), new ExternalLinkOptions())).Error);
        // El personal solo se enlaza por un correo que verifica el propio proveedor, no por TrustEmail (S-15).
        await users.CreateAsync(Mail("frank"), "Frank", null, [SecurityDefaults.AdministratorRole]);
        Assert.Equal(IdentityErrors.SubjectConflict, (await external.LinkAsync(new ExternalPerson($"sub-frank-{tag}", Mail("frank"), true, null, EmailVerifiedByProvider: false), existing)).Error);
        Assert.Null((await external.LinkAsync(new ExternalPerson($"sub-frank-{tag}", Mail("frank"), true, null), existing)).Error);

        // Un usuario bloqueado no entra.
        await users.SetLockedAsync(ana.Id, true);
        Assert.Equal(IdentityErrors.UserNotAllowed, (await external.LinkAsync(new ExternalPerson($"sub-ana-{tag}", Mail("ana"), true, null), existing)).Error);

        // Desenlazar deja que se enlace otra identidad por el correo (cambio de proveedor).
        await users.SetLockedAsync(ana.Id, false);
        await users.UnlinkExternalAsync(ana.Id);
        Assert.Null((await users.FindAsync(ana.Id))!.ExternalSubject);
        Assert.Equal(ana.Id, (await external.LinkAsync(new ExternalPerson($"sub-ana-new-{tag}", Mail("ana"), true, null), existing)).User!.Id);
    }
}
