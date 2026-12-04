using System.Security.Claims;
using Acme.Customers;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.ControlPlane;
using DotFoundry.Extensions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Licensing;
using DotFoundry.Runtime.Platform;
using DotFoundry.Security;
using DotFoundry.Security.Model;
using DotFoundry.Security.Services;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// The admin center: who gets in and what they see (super administrator, technician, owner), which pages belong to the
/// center and which to the environments, and that an owner cannot delete production environments or touch other
/// organizations.
/// </summary>
public class AdminCenterAccessTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly FakeTimeProvider Clock = new(new DateTimeOffset(2026, 11, 26, 8, 0, 0, TimeSpan.Zero));

    private sealed class Person(ClaimsPrincipal principal) : ICurrentUser
    {
        public Guid UserId => PlatformAdminCenterAccess.UserIdOf(principal) ?? Guid.Empty;
        public string DisplayName => "Someone";
        public ClaimsPrincipal Principal => principal;
        public IReadOnlyCollection<string> Roles => [.. principal.FindAll(ClaimTypes.Role).Select(c => c.Value)];
        public string? UserCode => null;
    }

    private sealed class FixedAccess(AdminCenterScope scope) : IAdminCenterAccess
    {
        public ValueTask<AdminCenterScope> ScopeAsync(ICurrentUser user, CancellationToken cancellationToken = default) => ValueTask.FromResult(scope);
    }

    private static ClaimsPrincipal Signed(Guid id, params string[] roles)
        => new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id.ToString()), .. roles.Select(r => new Claim(ClaimTypes.Role, r))], "test"));

    [Fact]
    public void Center_pages_run_only_in_the_control_plane_and_the_rest_only_in_environments()
    {
        Assert.True(AdminCenter.IsCenterPage(typeof(PlatformEnvironmentList)));
        Assert.True(AdminCenter.IsCenterPage(typeof(PlatformCustomerList)));
        Assert.True(AdminCenter.IsCenterPage(typeof(PlatformBackgroundJobList)));
        Assert.True(AdminCenter.IsCenterPage(typeof(DotFoundry.Security.Platform.OrganizationMemberList)));
        Assert.True(AdminCenter.IsCenterPage(typeof(DotFoundry.Security.Platform.CenterUserList)));
        Assert.True(AdminCenter.IsCenterPage(typeof(DotFoundry.Security.Platform.PlatformApiClientList)));
        Assert.False(AdminCenter.IsCenterPage(typeof(ExtensionPackageList)));
        Assert.False(AdminCenter.IsCenterPage(typeof(DotFoundry.Security.Platform.PlatformUserList)));
        Assert.False(AdminCenter.IsCenterPage(typeof(CustomerList)));
        // Without an environment (tests without a session) everything is allowed.
        Assert.True(AdminCenter.Fits(typeof(CustomerList), null));
    }

    [Fact]
    public void Scopes_cover_their_organizations_and_staff_covers_all()
    {
        var owner = AdminCenterScope.Owner(["contoso"]);
        Assert.Equal(AdminCenterLevel.Owner, owner.Level);
        Assert.True(owner.Covers("CONTOSO"));
        Assert.False(owner.Covers("fabrikam"));
        Assert.False(owner.IsStaff);
        Assert.Same(AdminCenterScope.None, AdminCenterScope.Owner([]));
        Assert.True(AdminCenterScope.Super.Covers("anything"));
        var denied = Assert.Throws<DotFoundry.Security.PermissionDeniedException>(() => owner.Require("fabrikam"));
        Assert.Contains(AdminCenterErrors.NotYourOrganization, denied.Message);
        Assert.Throws<DotFoundry.Security.PermissionDeniedException>(() => owner.RequireStaff());
        AdminCenterScope.Super.RequireStaff();
        Assert.True(PlatformAdminCenterAccess.IsOwnerRole("admin"));
        Assert.Equal(OrganizationRole.Owner, PlatformAdminCenterAccess.RoleOf("owner"));
        Assert.Equal(OrganizationRole.Member, PlatformAdminCenterAccess.RoleOf("member"));
    }

    [Fact]
    public async Task Levels_come_from_platform_roles_and_organization_ownership()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, Clock, typeof(Acme.Customers.Customer).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        await using var control = PlatformServices.Session(provider, registry.ControlPlane, company: null);
        var members = provider.GetRequiredService<OrganizationMembers>();
        var licensing = provider.GetRequiredService<LicensingState>();
        var service = control.ServiceProvider.GetRequiredService<ControlPlaneService>();
        await service.SaveCustomerAsync("contoso", "Contoso", null);
        var reserved = await Assert.ThrowsAsync<DotFoundry.Tables.PlatformException>(() => service.SaveCustomerAsync(AdminCenter.PathSegment, "Admin", null));
        Assert.Contains("reserved", reserved.Message);

        var ownerId = Guid.CreateVersion7();
        var memberId = Guid.CreateVersion7();
        await members.SaveAsync("contoso", ownerId, OrganizationRole.Owner, MemberSource.Local);
        await members.SaveAsync("contoso", memberId, OrganizationRole.Member, MemberSource.Local);

        Assert.Equal(AdminCenterLevel.Super, PlatformAdminCenterAccess.Of(Signed(Guid.NewGuid(), SecurityDefaults.AdministratorRole), members, licensing).Level);
        Assert.Equal(AdminCenterLevel.Technician, PlatformAdminCenterAccess.Of(Signed(Guid.NewGuid(), SecurityDefaults.TechnicianRole), members, licensing).Level);
        var owner = PlatformAdminCenterAccess.Of(Signed(ownerId), members, licensing);
        Assert.Equal(AdminCenterLevel.Owner, owner.Level);
        Assert.Equal(["contoso"], owner.Organizations);
        Assert.False(PlatformAdminCenterAccess.Of(Signed(memberId), members, licensing).IsAllowed);
        var client = new ClaimsPrincipal(new ClaimsIdentity([new Claim(SecurityDefaults.ClientIdClaim, "m2m"), new Claim(ClaimTypes.Role, SecurityDefaults.AdministratorRole)], "test"));
        Assert.False(PlatformAdminCenterAccess.Of(client, members, licensing).IsAllowed);

        // Membership: a member enters the environments of their organization, not another's; staff enter all of them.
        var membership = new OrganizationEnvironmentMembership(members, licensing);
        var production = registry.Default;
        Assert.False(membership.IsMember(Signed(memberId), production));
        Assert.True(membership.IsMember(Signed(Guid.NewGuid(), SecurityDefaults.TechnicianRole), production));
        await members.SaveAsync(production.CustomerCode, memberId, OrganizationRole.Member, MemberSource.Local);
        Assert.True(membership.IsMember(Signed(memberId), production));
    }

    [Fact]
    public async Task An_owner_sees_and_manages_only_their_organizations_and_cannot_delete_a_production()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, Clock, typeof(Acme.Customers.Customer).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        await using var control = PlatformServices.Session(provider, registry.ControlPlane, company: null);
        var sp = control.ServiceProvider;
        await sp.GetRequiredService<ControlPlaneService>().SaveCustomerAsync("fabrikam", "Fabrikam", null);
        var production = registry.Default;
        var user = new Person(Signed(Guid.NewGuid()));

        PlatformEnvironmentSource Environments(AdminCenterScope scope)
            => ActivatorUtilities.CreateInstance<PlatformEnvironmentSource>(sp, new FixedAccess(scope), (ICurrentUser)user);
        PlatformCustomerSource Customers(AdminCenterScope scope)
            => ActivatorUtilities.CreateInstance<PlatformCustomerSource>(sp, new FixedAccess(scope), (ICurrentUser)user);

        var mine = AdminCenterScope.Owner([production.CustomerCode]);
        var theirs = AdminCenterScope.Owner(["fabrikam"]);
        Assert.Contains(await Environments(mine).ReadAsync(TableSourceQuery.All, default), e => e.Name == production.Name);
        Assert.Empty(await Environments(theirs).ReadAsync(TableSourceQuery.All, default));
        Assert.Equal([production.CustomerCode], (await Customers(mine).ReadAsync(TableSourceQuery.All, default)).Select(c => c.Code));
        Assert.Contains(await Customers(AdminCenterScope.Super).ReadAsync(TableSourceQuery.All, default), c => c.Code == "fabrikam");
        Assert.False(Environments(AdminCenterScope.None).CanAccess(user));

        var row = new PlatformEnvironment { Name = production.Name, CustomerCode = production.CustomerCode, Type = EnvironmentType.Production };
        var denied = await Assert.ThrowsAsync<DotFoundry.Security.PermissionDeniedException>(() => Environments(mine).DeleteAsync(row, default));
        Assert.Contains(AdminCenterErrors.ProductionDelete, denied.Message);
        var foreign = await Assert.ThrowsAsync<DotFoundry.Security.PermissionDeniedException>(() => Environments(theirs).DeleteAsync(row, default));
        Assert.Contains(AdminCenterErrors.NotYourOrganization, foreign.Message);
        // Creating an organization is reserved to platform staff.
        await Assert.ThrowsAsync<DotFoundry.Security.PermissionDeniedException>(() => Customers(mine).InsertAsync(new PlatformCustomer { Code = "northwind", Name = "Northwind" }, default));
        // An owner creates a sandbox in their own organization, not in someone else's.
        var sandbox = await Environments(mine).InsertAsync(new PlatformEnvironment { Name = "owner-sandbox", CustomerCode = production.CustomerCode, Type = EnvironmentType.Sandbox, FirstCompany = "Main" }, default);
        Assert.Equal(EnvironmentType.Sandbox, sandbox.Type);
        await Assert.ThrowsAsync<DotFoundry.Security.PermissionDeniedException>(() =>
            Environments(mine).InsertAsync(new PlatformEnvironment { Name = "foreign-sandbox", CustomerCode = "fabrikam", Type = EnvironmentType.Sandbox, FirstCompany = "Main" }, default));
    }
}

/// <summary>
/// Scoped roles: in an organization or an environment, and the owner's default SUPER, which can be removed.
/// </summary>
public class AdminCenterRoleTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private ServiceProvider _services = null!;

    public async ValueTask InitializeAsync()
    {
        if (!pg.IsAvailable) return;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<SecurityDbContext>(options => options.UseNpgsql(pg.ConnectionString, n => n.MigrationsHistoryTable("__migrations", SecurityDefaults.Schema)).UseOpenIddict<Guid>());
        services.AddIdentityCore<AppUser>(o => { o.Password.RequiredLength = 8; o.Password.RequireNonAlphanumeric = false; o.Password.RequireUppercase = false; o.Password.RequireLowercase = false; o.Password.RequireDigit = false; })
            .AddRoles<AppRole>().AddEntityFrameworkStores<SecurityDbContext>();
        services.AddSingleton<PermissionCache>();
        services.AddSingleton<RoleAssignments>();
        services.AddScoped<UserService>();
        services.AddScoped<RoleService>();
        services.AddHttpContextAccessor();
        services.AddOpenIddict().AddCore(core =>
        {
            core.UseEntityFrameworkCore().UseDbContext<SecurityDbContext>().ReplaceDefaultEntities<Guid>();
            core.ReplaceApplicationManager(typeof(DotFoundryApplicationManager<>));
        });
        _services = services.BuildServiceProvider();
        using var scope = _services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<SecurityDbContext>().Database.MigrateAsync();
        await SecurityBootstrap.SeedAsync(scope.ServiceProvider, new SecurityOptions.AdminOptions(), NullLogger.Instance);
    }

    public async ValueTask DisposeAsync()
    {
        if (_services is not null) await _services.DisposeAsync();
    }

    [Fact]
    public async Task Roles_apply_in_their_environment_or_the_whole_organization_and_the_owner_default_is_given_once()
    {
        pg.SkipIfUnavailable();
        Guid userId;
        using (var scope = _services.CreateScope())
            userId = (await scope.ServiceProvider.GetRequiredService<UserService>().CreateAsync($"owner-{Guid.NewGuid():N}@example.com", "Owner", null, [])).Id;
        var assignments = _services.GetRequiredService<RoleAssignments>();

        await assignments.GrantOwnerDefaultsAsync(userId, "contoso", ["contoso-prod", "contoso-test"]);
        Assert.Equal([SecurityDefaults.SuperuserRole], assignments.RolesIn(userId, "contoso", "contoso-prod"));
        Assert.Empty(assignments.RolesIn(userId, "fabrikam", "contoso-prod"));

        // Once removed inside the environment, it does not come back on its own.
        await assignments.RemoveAsync(userId, SecurityDefaults.SuperuserRole, "contoso", "contoso-prod");
        await assignments.GrantOwnerDefaultsAsync(userId, "contoso", ["contoso-prod", "contoso-test"]);
        Assert.Empty(assignments.RolesIn(userId, "contoso", "contoso-prod"));
        Assert.Equal([SecurityDefaults.SuperuserRole], assignments.RolesIn(userId, "contoso", "contoso-test"));

        // A role for the whole organization applies in all its environments.
        await assignments.AddAsync(userId, SecurityDefaults.SuperuserRole, "contoso", null);
        Assert.Equal([SecurityDefaults.SuperuserRole], assignments.RolesIn(userId, "contoso", "contoso-prod"));
        await Assert.ThrowsAsync<DotFoundry.Tables.PlatformException>(() => assignments.AddAsync(userId, SecurityDefaults.SuperuserRole, "contoso", null));

        // Platform roles are not assigned within an organization (DF0356).
        var platform = await Assert.ThrowsAsync<DotFoundry.Tables.PlatformException>(() => assignments.AddAsync(userId, SecurityDefaults.AdministratorRole, "contoso", null));
        Assert.Contains(AdminCenterErrors.PlatformRole, platform.Message);

        // Nor is a role from another organization.
        using (var scope = _services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<RoleService>().SaveAsync(null, "Fabrikam clerk", null, [], customerCode: "fabrikam");
        var foreign = await Assert.ThrowsAsync<DotFoundry.Tables.PlatformException>(() => assignments.AddAsync(userId, "Fabrikam clerk", "contoso", null));
        Assert.Contains(AdminCenterErrors.NotYourOrganization, foreign.Message);

        // Deleting the environment removes its assignments and its marker.
        await assignments.ForgetEnvironmentAsync("contoso-test");
        Assert.DoesNotContain(assignments.Of(userId, "contoso"), a => a.EnvironmentName == "contoso-test");
    }
}
