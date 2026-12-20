using Acme.Customers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Security;
using DotFoundry.Security.Model;
using DotFoundry.Security.Services;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Effective permissions, action rules and sign-in tickets: pure logic, no database.</summary>
public class PermissionTests
{
    private static readonly MetadataModel Model = MetadataCompiler.Compile(typeof(Customer).Assembly);
    private static readonly MetadataModelProvider Models = new(Model);
    private static PageMetadata List => Model.FindPage(typeof(CustomerList).FullName!)!;

    private static PermissionSetEntry Table(string name, bool read = false, bool insert = false, bool modify = false, bool delete = false)
        => new() { ObjectType = PermissionObjectType.Table, ObjectName = name, Read = read, Insert = insert, Modify = modify, Delete = delete };

    private static PermissionSetEntry Page(string name) => new() { ObjectType = PermissionObjectType.Page, ObjectName = name, Execute = true };

    [Theory]
    [InlineData("/customers?x=1", "/customers?x=1")]
    [InlineData("//evil.example", "/")]
    [InlineData("/\\evil.example", "/")]
    [InlineData("https://evil.example", "/")]
    [InlineData("/a\nb", "/")]
    [InlineData(null, "/")]
    public void A_return_address_only_stays_in_the_application(string? returnUrl, string expected)
        => Assert.Equal(expected, DotFoundry.Security.Endpoints.SecurityEndpoints.Local(returnUrl));

    [Fact]
    public void A_permission_line_offers_and_shows_objects_of_its_type_by_caption()
    {
        var model = MetadataCompiler.Compile(typeof(DotFoundry.Runtime.Extensions.SystemExtension).Assembly, typeof(DotFoundry.ControlPlane.ControlPlaneExtension).Assembly, typeof(DotFoundry.Security.Platform.SecurityExtension).Assembly);
        var entries = model.Table(typeof(DotFoundry.Security.Platform.PlatformPermissionEntry));
        var relation = entries.Fields.Single(f => f.Name == "object_name").Relation!;
        Assert.False(relation.ShowKey);
        Assert.Equal("caption", relation.DisplayField!.Name);

        var line = new DotFoundry.Security.Platform.PlatformPermissionEntry { ObjectType = PermissionObjectType.Page };
        var filter = Assert.Single(RelationChecks.TargetFilters(relation, line));
        Assert.Equal(nameof(DotFoundry.Security.Platform.PlatformObject.ObjectType), filter.Property);
        Assert.Equal(PermissionObjectType.Page, filter.Value);
    }

    [Fact]
    public void Effective_permissions_are_the_union_of_the_entries_plus_the_wildcards()
    {
        var effective = EffectivePermissions.From([
            Table("acme_customers.customer", read: true),
            Table("acme_customers.customer", modify: true),
            Table(SecurityDefaults.AnyObject, read: true),
            Page(typeof(CustomerList).FullName!),
        ]);
        Assert.True(effective.Can("acme_customers.customer", TablePermission.Read | TablePermission.Modify));
        Assert.False(effective.Can("acme_customers.customer", TablePermission.Delete));
        Assert.True(effective.Can("dotfoundry.extension_package", TablePermission.Read));
        Assert.False(effective.Can("dotfoundry.extension_package", TablePermission.Insert));
        Assert.True(effective.CanRun(typeof(CustomerList).FullName!));
        Assert.False(effective.CanRun(typeof(CustomerCard).FullName!));
        Assert.False(effective.IsSuper);
        Assert.True(EffectivePermissions.From([Table(SecurityDefaults.AnyObject, true, true, true, true), Page(SecurityDefaults.AnyObject)]).IsSuper);
        Assert.False(EffectivePermissions.None.Can("x", TablePermission.Read));
    }

    [Fact]
    public void An_embedded_circuit_only_reads_whatever_the_clients_roles_give()
    {
        var embedded = new EmbeddedPrincipal();
        embedded.Use("erp-connector", ["SUPER"]);
        var permissions = PrincipalPermissions.For(EffectivePermissions.Super, Models, new Embedded(embedded.Principal!));
        Assert.True(permissions.Can<Customer>(TablePermission.Read));
        Assert.False(permissions.Can<Customer>(TablePermission.Modify));
        Assert.False(permissions.Can<Customer>(TablePermission.Insert));
        Assert.False(permissions.CanTable("acme_customers.customer", TablePermission.Delete));
        Assert.False(permissions.IsSuper);
        Assert.True(permissions.CanRun(typeof(CustomerList)));
        Assert.True(EmbeddedPrincipal.IsEmbedded(embedded.Principal!));
        Assert.Equal("erp-connector", embedded.Principal!.FindFirst(SecurityDefaults.ClientIdClaim)?.Value);
    }

    private sealed class Embedded(System.Security.Claims.ClaimsPrincipal principal) : DotFoundry.Extensions.ICurrentUser
    {
        public Guid UserId => Guid.Empty;
        public string DisplayName => "embedded";
        public System.Security.Claims.ClaimsPrincipal Principal => principal;
        public IReadOnlyCollection<string> Roles => ["SUPER"];
        public string? UserCode => null;
    }

    [Fact]
    public void Principal_permissions_translate_types_to_names_and_require_throws()
    {
        var permissions = PrincipalPermissions.For(EffectivePermissions.From([Table("acme_customers.customer", read: true), Page(typeof(CustomerList).FullName!)]), Models);
        Assert.True(permissions.Can<Customer>(TablePermission.Read));
        Assert.False(permissions.Can<Customer>(TablePermission.Read | TablePermission.Insert));
        Assert.True(permissions.CanRun(typeof(CustomerList)));
        Assert.False(permissions.CanRun(typeof(CustomerScrollList)));
        var error = Assert.Throws<PermissionDeniedException>(() => permissions.Require<Customer>(TablePermission.Insert | TablePermission.Delete));
        Assert.Contains("insert, delete", error.Message);
        Assert.Contains("Customer", error.Message);
        Assert.Throws<PermissionDeniedException>(() => permissions.RequireRun(typeof(CustomerScrollList)));
        Assert.True(PrincipalPermissions.For(EffectivePermissions.Super, Models).IsSuper);
    }

    [Fact]
    public void Action_rules_combine_table_other_table_and_page_permissions()
    {
        var permissions = PrincipalPermissions.For(EffectivePermissions.From([
            Table("acme_customers.customer", read: true, modify: true),
            Table("dotfoundry.extension_package", read: true),
            Page(typeof(CustomerList).FullName!),
        ]), Models);
        Assert.True(ActionPermissions.IsAllowed(permissions, List, null));
        Assert.True(ActionPermissions.IsAllowed(permissions, List, "Modify"));
        Assert.True(ActionPermissions.IsAllowed(permissions, List, "Read|Modify"));
        Assert.False(ActionPermissions.IsAllowed(permissions, List, "Delete"));
        Assert.True(ActionPermissions.IsAllowed(permissions, List, "dotfoundry.extension_package:Read"));
        Assert.False(ActionPermissions.IsAllowed(permissions, List, "dotfoundry.extension_package:Modify"));
        Assert.True(ActionPermissions.IsAllowed(permissions, List, $"Modify, page:{typeof(CustomerList).FullName}"));
        Assert.False(ActionPermissions.IsAllowed(permissions, List, $"page:{typeof(CustomerCard).FullName}"));
        // Without permission to run the page there is no action, whatever it declares.
        var none = PrincipalPermissions.For(EffectivePermissions.None, Models);
        Assert.False(ActionPermissions.IsAllowed(none, List, null));
        Assert.True(ActionPermissions.IsAllowed(PrincipalPermissions.For(EffectivePermissions.Super, Models), List, "Delete, page:X"));
    }

    [Fact]
    public async Task The_action_authorizer_applies_the_declared_permission_of_the_action()
    {
        var model = MetadataCompiler.Compile(typeof(Customer).Assembly);
        var list = model.FindPage(typeof(CustomerList).FullName!)!;
        var block = list.Actions.Single(a => a.Name == nameof(CustomerList.Block));
        Assert.Equal("Modify", block.Permission);
        var reader = PrincipalPermissions.For(EffectivePermissions.From([Table("acme_customers.customer", read: true), Page(typeof(CustomerList).FullName!)]), Models);
        var editor = PrincipalPermissions.For(EffectivePermissions.From([Table("acme_customers.customer", read: true, modify: true), Page(typeof(CustomerList).FullName!)]), Models);
        var user = new DevelopmentUser();
        Assert.False(await new PermissionActionAuthorizer(reader).IsAllowedAsync(list, block, user));
        Assert.True(await new PermissionActionAuthorizer(editor).IsAllowedAsync(list, block, user));
        // Without permission on the page, no action (not even those that declare no permission).
        var noPage = PrincipalPermissions.For(EffectivePermissions.From([Table("acme_customers.customer", true, true, true, true)]), Models);
        Assert.False(await new PermissionActionAuthorizer(noPage).IsAllowedAsync(list, block, user));
    }

    [Fact]
    public async Task An_action_without_permission_takes_the_one_of_its_area()
    {
        // Without Permission, Process requires Modify on the page's table and the rest, Read.
        var model = MetadataCompiler.Compile(typeof(Customer).Assembly);
        var list = model.FindPage(typeof(CustomerList).FullName!)!;
        var unblock = list.Actions.Single(a => a.Name == nameof(CustomerList.Unblock));
        var statistics = list.Actions.Single(a => a.Area == DotFoundry.Pages.ActionArea.Reports);
        Assert.Null(unblock.Permission);
        Assert.Equal("Modify", unblock.EffectivePermission);
        Assert.Equal("Read", statistics.EffectivePermission);
        var reader = PrincipalPermissions.For(EffectivePermissions.From([Table("acme_customers.customer", read: true), Page(typeof(CustomerList).FullName!)]), Models);
        var user = new DevelopmentUser();
        Assert.False(await new PermissionActionAuthorizer(reader).IsAllowedAsync(list, unblock, user));
        Assert.True(await new PermissionActionAuthorizer(reader).IsAllowedAsync(list, statistics, user));
    }

    [Fact]
    public void A_scope_without_identity_is_anonymous_unless_it_is_a_platform_process()
    {
        // A scope without a circuit or request must not act as the system with all permissions.
        var services = new ServiceCollection().AddScoped<DotFoundry.Runtime.Security.ScopeIdentity>().BuildServiceProvider();
        using var scope = services.CreateScope();
        var http = new Microsoft.AspNetCore.Http.HttpContextAccessor();
        Assert.False(new PrincipalCurrentUser(scope.ServiceProvider, http).Principal.Identity!.IsAuthenticated);
        using var process = services.CreateScope();
        process.ServiceProvider.GetRequiredService<DotFoundry.Runtime.Security.ScopeIdentity>().IsSystem = true;
        Assert.Equal(SystemUser.AuthenticationType, new PrincipalCurrentUser(process.ServiceProvider, http).Principal.Identity!.AuthenticationType);
    }

    [Fact]
    public void An_address_that_fails_too_often_has_to_wait()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var throttle = new LoginThrottle(clock);
        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
        {
            Assert.True(throttle.IsAllowed("10.0.0.1"));
            throttle.Failed("10.0.0.1");
        }
        Assert.False(throttle.IsAllowed("10.0.0.1"));
        Assert.True(throttle.IsAllowed("10.0.0.2"));
        clock.Advance(LoginThrottle.Window + TimeSpan.FromSeconds(1));
        Assert.True(throttle.IsAllowed("10.0.0.1"));
    }

    [Fact]
    public void Login_tickets_are_single_use_and_bound_to_their_purpose()
    {
        var tickets = new LoginTickets(new EphemeralDataProtectionProvider(), new MemoryCache(new MemoryCacheOptions()));
        var user = Guid.NewGuid();
        var ticket = tickets.Issue(LoginTickets.SignIn, user, persistent: true);
        Assert.Null(tickets.Redeem(ticket, LoginTickets.SignOut));
        var opened = tickets.Redeem(ticket, LoginTickets.SignIn);
        Assert.NotNull(opened);
        Assert.Equal(user, opened.UserId);
        Assert.True(opened.Persistent);
        Assert.Null(tickets.Redeem(ticket, LoginTickets.SignIn));
        Assert.Null(tickets.Redeem("garbage", LoginTickets.SignIn));
    }

    [Fact]
    public void Certificates_are_created_once_and_reloaded_with_their_private_key()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"dotfoundry-keys-{Guid.NewGuid():N}");
        try
        {
            var first = SecurityCertificates.Signing(dir);
            var again = SecurityCertificates.Signing(dir);
            Assert.True(first.HasPrivateKey);
            Assert.Equal(first.Thumbprint, again.Thumbprint);
            Assert.NotEqual(first.Thumbprint, SecurityCertificates.Encryption(dir).Thumbprint);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}

/// <summary>With PostgreSQL: security startup, the permission cache and TableService's denial.</summary>
public class SecurityDatabaseTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly MetadataModel Model = MetadataCompiler.Compile(typeof(Customer).Assembly);
    private static readonly FakeTimeProvider Clock = new(new DateTimeOffset(2026, 10, 10, 8, 0, 0, TimeSpan.Zero));
    private ServiceProvider _services = null!;

    public async ValueTask InitializeAsync()
    {
        if (!pg.IsAvailable) return;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<SecurityDbContext>(options => options.UseNpgsql(pg.ConnectionString, n => n.MigrationsHistoryTable("__migrations", SecurityDefaults.Schema)).UseOpenIddict<Guid>());
        services.AddIdentityCore<AppUser>(o => { o.Password.RequiredLength = 8; o.Password.RequireNonAlphanumeric = false; o.Password.RequireUppercase = false; o.Password.RequireLowercase = false; o.Password.RequireDigit = false; })
            .AddRoles<AppRole>().AddEntityFrameworkStores<SecurityDbContext>()
            .AddDefaultTokenProviders();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddSingleton<PermissionCache>();
        services.AddScoped<UserService>();
        services.AddHttpContextAccessor();
        services.AddOpenIddict().AddCore(core =>
        {
            core.UseEntityFrameworkCore().UseDbContext<SecurityDbContext>().ReplaceDefaultEntities<Guid>();
            core.ReplaceApplicationManager(typeof(DotFoundryApplicationManager<>));
        });
        _services = services.BuildServiceProvider();
        using var scope = _services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<SecurityDbContext>().Database.MigrateAsync();
        await using var context = pg.CreateContext(Model, time: Clock);
        await pg.Synchronizer(context).SynchronizeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_services is not null) await _services.DisposeAsync();
    }

    [Fact]
    public async Task Bootstrap_seeds_super_administrator_and_the_first_user_once()
    {
        pg.SkipIfUnavailable();
        var admin = new SecurityOptions.AdminOptions { Email = "root@example.com", Password = "Root12345", Name = "Root" };
        using (var scope = _services.CreateScope())
            await SecurityBootstrap.SeedAsync(scope.ServiceProvider, admin, NullLogger.Instance);
        using (var scope = _services.CreateScope())
            await SecurityBootstrap.SeedAsync(scope.ServiceProvider, new SecurityOptions.AdminOptions { Email = admin.Email, Password = "Changed12345" }, NullLogger.Instance);

        using var check = _services.CreateScope();
        var db = check.ServiceProvider.GetRequiredService<SecurityDbContext>();
        var users = check.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = Assert.Single(await db.Users.ToListAsync());
        Assert.Equal("root@example.com", user.Email);
        Assert.True(await users.CheckPasswordAsync(user, "Root12345"));
        Assert.Contains(SecurityDefaults.AdministratorRole, await users.GetRolesAsync(user));
        Assert.Equal("ROOT", user.UserCode);
        // The web app itself is a public OpenIddict client (code + PKCE), created only once.
        var applications = check.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictApplicationManager>();
        Assert.NotNull(await applications.FindByClientIdAsync(FirstPartyClient.ClientId));
        Assert.Single(await db.PermissionSets.Where(s => s.Code == SecurityDefaults.SuperPermissionSet).ToListAsync());

        var cache = _services.GetRequiredService<PermissionCache>();
        Assert.True(cache.For([SecurityDefaults.AdministratorRole]).IsSuper);
        Assert.False(cache.For(["Nobody"]).CanRun(typeof(CustomerList).FullName!));
        Assert.Same(EffectivePermissions.None, cache.For([]));
    }

    [Fact]
    public async Task A_password_set_by_an_administrator_has_to_be_changed_and_two_step_verification_works()
    {
        pg.SkipIfUnavailable();
        using var scope = _services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<UserService>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var accounts = new AccountSecurity(users);
        // Creating a user with a password makes it temporary; changing it clears the flag.
        var user = await service.CreateAsync($"twostep-{Guid.NewGuid():N}@example.com", "Two Step", "Provisional-1234", []);
        Assert.True(await accounts.MustChangePasswordAsync(user));
        await service.ChangePasswordAsync(user.Id, "Provisional-1234", "My-own-password-1");
        Assert.False(await accounts.MustChangePasswordAsync(user));
        await service.ResetPasswordAsync(user.Id, "Reset-by-admin-1");
        Assert.True(await accounts.MustChangePasswordAsync(user));

        // The authenticator app: a new key, the first code activates it and yields ten one-time recovery codes.
        user = (await users.FindByIdAsync(user.Id.ToString()))!;
        var (_, uri) = await accounts.NewAuthenticatorAsync(user, "DotFoundry");
        Assert.StartsWith("otpauth://totp/DotFoundry:", uri);
        var key = (await users.GetAuthenticatorKeyAsync(user))!;
        Assert.Null(await accounts.EnableTwoFactorAsync(user, "000000" == Totp(key) ? "111111" : "000000"));
        var codes = await accounts.EnableTwoFactorAsync(user, Totp(key));
        Assert.NotNull(codes);
        Assert.Equal(AccountSecurity.RecoveryCodes, codes.Count);
        Assert.True(await users.GetTwoFactorEnabledAsync(user));
        Assert.True(await accounts.VerifyTwoFactorAsync(user, codes[0]));
        Assert.False(await accounts.VerifyTwoFactorAsync(user, codes[0]));
        Assert.False(await accounts.VerifyTwoFactorAsync(user, "abc"));
        await accounts.DisableTwoFactorAsync(user);
        Assert.False(await users.GetTwoFactorEnabledAsync(user));
        Assert.Null(await accounts.AuthenticatorAsync(user, "DotFoundry"));
        // The startup test counts the users in the shared database.
        await users.DeleteAsync(user);
    }

    /// <summary>The TOTP code (RFC 6238, SHA-1, 30 s, 6 digits) of a base32 key, as the app computes it.</summary>
    private static string Totp(string base32)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = string.Concat(base32.ToUpperInvariant().Where(alphabet.Contains).Select(c => Convert.ToString(alphabet.IndexOf(c), 2).PadLeft(5, '0')));
        var key = Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2)).ToArray();
        var counter = BitConverter.GetBytes(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        if (BitConverter.IsLittleEndian) Array.Reverse(counter);
        var hash = new System.Security.Cryptography.HMACSHA1(key).ComputeHash(counter);
        var offset = hash[^1] & 0xf;
        var value = ((hash[offset] & 0x7f) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (value % 1_000_000).ToString("D6");
    }

    private sealed class Visitor : DotFoundry.Extensions.ICurrentUser
    {
        public Guid UserId => Guid.Empty;
        public string DisplayName => "Visitor";
        public System.Security.Claims.ClaimsPrincipal Principal { get; } = new(new System.Security.Claims.ClaimsIdentity());
        public IReadOnlyCollection<string> Roles => [];
        public string? UserCode => null;
    }

    [Fact]
    public async Task Visitors_without_a_session_get_what_the_anonymous_role_has()
    {
        pg.SkipIfUnavailable();
        using (var seed = _services.CreateScope())
            await SecurityBootstrap.SeedAsync(seed.ServiceProvider, new SecurityOptions.AdminOptions(), NullLogger.Instance);
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SecurityDbContext>();
        var cache = _services.GetRequiredService<PermissionCache>();
        var models = new MetadataModelProvider(Model);
        var anonymous = await db.Roles.SingleAsync(r => r.Name == SecurityDefaults.AnonymousRole);
        Assert.True(anonymous.IsSystem);
        // Newly created, it has no permission sets: a visitor opens nothing.
        Assert.False(new PrincipalPermissions(new Visitor(), cache, models).CanRun(typeof(CustomerList)));

        var set = await new PermissionSetService(db, cache).SaveAsync(null, "public-customers", "Public customer list", [
            new PermissionEntryInput(PermissionObjectType.Table, "acme_customers.customer", true, false, false, false, false),
            new PermissionEntryInput(PermissionObjectType.Page, typeof(CustomerList).FullName!, false, false, false, false, true),
        ]);
        db.RolePermissionSets.Add(new RolePermissionSet { RoleId = anonymous.Id, PermissionSetId = set.Id });
        await db.SaveChangesAsync();
        cache.Invalidate();
        var visitor = new PrincipalPermissions(new Visitor(), cache, models);
        Assert.True(visitor.CanRun(typeof(CustomerList)));
        Assert.True(visitor.Can(typeof(Customer), TablePermission.Read));
        Assert.False(visitor.Can(typeof(Customer), TablePermission.Insert));
        Assert.False(visitor.IsSuper);
    }

    private sealed class Signed(bool client) : DotFoundry.Extensions.ICurrentUser
    {
        public Guid UserId => Guid.Empty;
        public string DisplayName => "Someone";
        public System.Security.Claims.ClaimsPrincipal Principal { get; } = new(new System.Security.Claims.ClaimsIdentity(
            client ? [new System.Security.Claims.Claim(SecurityDefaults.ClientIdClaim, "m2m")] : [], "test"));
        public IReadOnlyCollection<string> Roles => ["Nobody"];
        public string? UserCode => null;
    }

    [Fact]
    public async Task Every_signed_in_user_has_the_login_set_but_api_clients_do_not()
    {
        pg.SkipIfUnavailable();
        using (var seed = _services.CreateScope())
            await SecurityBootstrap.SeedAsync(seed.ServiceProvider, new SecurityOptions.AdminOptions(), NullLogger.Instance);
        var cache = _services.GetRequiredService<PermissionCache>();
        cache.Invalidate();
        var models = new MetadataModelProvider(Model);
        // A role without permission sets: a person opens "My settings" through LOGIN; an M2M client with that role
        // does not.
        var person = new PrincipalPermissions(new Signed(client: false), cache, models);
        Assert.True(person.CanRun(typeof(DotFoundry.Security.Platform.UserSettingsCard)));
        Assert.True(person.CanTable($"{SecurityDefaults.Schema}.user_settings", TablePermission.Modify));
        Assert.False(person.CanTable($"{SecurityDefaults.Schema}.user_settings", TablePermission.Delete));
        Assert.False(person.CanRun(typeof(CustomerList)));
        var client = new PrincipalPermissions(new Signed(client: true), cache, models);
        Assert.False(client.CanRun(typeof(DotFoundry.Security.Platform.UserSettingsCard)));
        Assert.False(client.CanTable($"{SecurityDefaults.Schema}.user_settings", TablePermission.Read));
    }

    [Fact]
    public async Task Permission_set_changes_reach_roles_through_the_cache()
    {
        pg.SkipIfUnavailable();
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SecurityDbContext>();
        var cache = _services.GetRequiredService<PermissionCache>();
        var sets = new PermissionSetService(db, cache);
        var roles = new RoleService(db, scope.ServiceProvider.GetRequiredService<RoleManager<AppRole>>(), scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>(), cache);

        var set = await sets.SaveAsync(null, "readers", "Read customers", [
            new PermissionEntryInput(PermissionObjectType.Table, "acme_customers.customer", true, false, false, false, false),
            new PermissionEntryInput(PermissionObjectType.Page, typeof(CustomerList).FullName!, false, false, false, false, true),
            new PermissionEntryInput(PermissionObjectType.Table, "dotfoundry.extension_package", false, false, false, false, false),   // empty: not saved
        ]);
        Assert.Equal("READERS", set.Code);
        Assert.Equal(2, set.Entries.Count);
        var role = await roles.SaveAsync(null, "Readers", null, [set.Id]);
        var effective = cache.For(["Readers"]);
        Assert.True(effective.Can("acme_customers.customer", TablePermission.Read));
        Assert.False(effective.Can("acme_customers.customer", TablePermission.Modify));

        await sets.SaveAsync(set.Id, "readers", "Read and change customers", [new PermissionEntryInput(PermissionObjectType.Table, "acme_customers.customer", true, false, true, false, false)]);
        Assert.True(cache.For(["Readers"]).Can("acme_customers.customer", TablePermission.Modify));
        Assert.False(cache.For(["Readers"]).CanRun(typeof(CustomerList).FullName!));

        await Assert.ThrowsAsync<Tables.PlatformException>(() => sets.SaveAsync(null, "READERS", "Duplicate", []));
        await roles.DeleteAsync(role.Id);
        Assert.False(cache.For(["Readers"]).Can("acme_customers.customer", TablePermission.Read));
    }

    [Fact]
    public async Task Table_service_refuses_what_the_permissions_do_not_grant()
    {
        pg.SkipIfUnavailable();
        var table = Model.Table(typeof(Customer));
        var models = new MetadataModelProvider(Model);
        var readOnly = new TableService(new Factory(pg, Model, Clock), Clock,
            PrincipalPermissions.For(EffectivePermissions.From([new PermissionSetEntry { ObjectType = PermissionObjectType.Table, ObjectName = "acme_customers.customer", Read = true }]), models));
        var full = new TableService(new Factory(pg, Model, Clock), Clock, PrincipalPermissions.For(EffectivePermissions.Super, models));
        var none = new TableService(new Factory(pg, Model, Clock), Clock, PrincipalPermissions.For(EffectivePermissions.None, models));

        var saved = await full.SaveAsync(table, new Customer { No = "P001", Name = "Permisos" }, null);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => readOnly.SaveAsync(table, new Customer { No = "P002", Name = "No" }, null));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => readOnly.DeleteAsync(table, [saved.Entity.SystemId]));
        Assert.NotNull(await readOnly.FindAsync(table, saved.Entity.SystemId));
        Assert.Equal(1, (await readOnly.ListAsync(table, new ListQuery { Filters = [new ListFilter(nameof(Customer.No), ListOperator.Equals, "P001")] })).Total);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => none.ListAsync(table, new ListQuery()));
        Assert.Equal(1, await full.DeleteAsync(table, [saved.Entity.SystemId]));
    }

    /// <summary>Minimal factory over the test database, with the fake clock.</summary>
    private sealed class Factory(PostgresFixture pg, MetadataModel model, TimeProvider time) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model, time: time);
    }
}
