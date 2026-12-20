using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using DotFoundry.Runtime.Email;
using DotFoundry.Security;
using DotFoundry.Security.Model;
using DotFoundry.Security.Services;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Several credentials per API client: each secret is checked against the client's active credentials, the one that
/// matched goes into the token, and revoking or expiring it stops both the secret and its tokens.
/// </summary>
[Collection(SignInSettingsCollection.Name)]
public class ApiClientCredentialTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private Task<InstanceEmailTests.Setup> StartAsync() => InstanceEmailTests.StartAsync(pg, services =>
    {
        services.AddOpenIddict().AddCore(core =>
        {
            core.UseEntityFrameworkCore().UseDbContext<SecurityDbContext>().ReplaceDefaultEntities<Guid>();
            core.ReplaceApplicationManager(typeof(DotFoundryApplicationManager<>));
        });
        services.AddHttpContextAccessor();
        services.AddSingleton<PermissionCache>();
        services.AddSingleton<ActiveApiClients>();
        services.AddScoped<ApiClientCredentialMatch>();
        services.AddScoped<ApiClientService>();
        services.AddSingleton(ApiCredentialExpiryNotices.Template());
        services.AddTransient<ApiCredentialExpiryNotices>();
    });

    private static async Task<ApiClientCredentials> CreateAsync(InstanceEmailTests.Setup setup, string? organization = null)
    {
        using var scope = setup.Provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApiClientService>().CreateAsync($"Client {Guid.NewGuid():N}", [], organization: organization, createdBy: "owner@example.com");
    }

    private static async Task<T> WithAsync<T>(InstanceEmailTests.Setup setup, Func<ApiClientService, Task<T>> run)
    {
        using var scope = setup.Provider.CreateScope();
        return await run(scope.ServiceProvider.GetRequiredService<ApiClientService>());
    }

    /// <summary>What OpenIddict does at the token endpoint: the secret check, and the credential it recorded.</summary>
    private static async Task<(bool Valid, Guid? Credential)> ValidateAsync(InstanceEmailTests.Setup setup, string clientId, string secret)
    {
        using var scope = setup.Provider.CreateScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var application = await applications.FindByClientIdAsync(clientId) ?? throw new InvalidOperationException("No client.");
        var valid = await applications.ValidateClientSecretAsync(application, secret);
        return (valid, scope.ServiceProvider.GetRequiredService<ApiClientCredentialMatch>().CredentialId);
    }

    [Fact]
    public async Task A_new_client_gets_a_first_credential_that_lasts_a_year()
    {
        await using var setup = await StartAsync();
        var client = await CreateAsync(setup);

        var credentials = await WithAsync(setup, c => c.CredentialsAsync(client.Id));
        var initial = Assert.Single(credentials);
        Assert.Equal(client.CredentialId, initial.Id);
        Assert.Equal("Initial", initial.Name);
        Assert.Equal("owner@example.com", initial.CreatedBy);
        Assert.Equal(setup.Clock.GetUtcNow() + ApiClientService.DefaultCredentialLifetime, initial.ExpiresAt);
        Assert.Equal((true, initial.Id), await ValidateAsync(setup, client.ClientId, client.Secret!));
        Assert.False((await ValidateAsync(setup, client.ClientId, "wrong")).Valid);
    }

    [Fact]
    public async Task A_secret_is_rotated_without_downtime_and_the_revoked_one_stops_with_its_tokens()
    {
        await using var setup = await StartAsync();
        var client = await CreateAsync(setup);
        var added = await WithAsync(setup, c => c.AddCredentialAsync(client.Id, "Rotation", TimeSpan.FromDays(90), "owner@example.com"));

        Assert.Equal((true, client.CredentialId), await ValidateAsync(setup, client.ClientId, client.Secret!));
        Assert.Equal((true, added.CredentialId), await ValidateAsync(setup, client.ClientId, added.Secret!));
        var active = setup.Provider.GetRequiredService<ActiveApiClients>();
        Assert.True(await active.IsCredentialActiveAsync(client.CredentialId.ToString()));

        await WithAsync(setup, async c => { await c.RevokeCredentialAsync(client.Id, client.CredentialId!.Value, "owner@example.com"); return 0; });

        Assert.Equal((false, (Guid?)null), await ValidateAsync(setup, client.ClientId, client.Secret!));
        Assert.True((await ValidateAsync(setup, client.ClientId, added.Secret!)).Valid);
        Assert.False(await active.IsCredentialActiveAsync(client.CredentialId.ToString()));
        Assert.True(await active.IsCredentialActiveAsync(added.CredentialId.ToString()));
        var revoked = (await WithAsync(setup, c => c.CredentialsAsync(client.Id))).Single(c => c.Id == client.CredentialId);
        Assert.Equal("owner@example.com", revoked.RevokedBy);
    }

    [Fact]
    public async Task An_expired_credential_no_longer_gets_tokens()
    {
        await using var setup = await StartAsync();
        var client = await CreateAsync(setup);
        var shortLived = await WithAsync(setup, c => c.AddCredentialAsync(client.Id, "Short", TimeSpan.FromDays(5)));

        setup.Clock.Advance(TimeSpan.FromDays(6));

        Assert.False((await ValidateAsync(setup, client.ClientId, shortLived.Secret!)).Valid);
        Assert.True((await ValidateAsync(setup, client.ClientId, client.Secret!)).Valid);
        Assert.False(await setup.Provider.GetRequiredService<ActiveApiClients>().IsCredentialActiveAsync(shortLived.CredentialId.ToString()));
    }

    [Fact]
    public async Task A_client_has_at_most_ten_active_credentials_of_at_most_two_years()
    {
        await using var setup = await StartAsync();
        var client = await CreateAsync(setup);
        for (var i = 1; i < ApiClientService.MaxActiveCredentials; i++)
            await WithAsync(setup, c => c.AddCredentialAsync(client.Id, $"Key {i}", TimeSpan.FromDays(30)));

        var full = await Assert.ThrowsAsync<PlatformException>(() => WithAsync(setup, c => c.AddCredentialAsync(client.Id, "One more", TimeSpan.FromDays(30))));
        Assert.Contains(ApiCredentialErrors.Limit, full.Message);

        await WithAsync(setup, async c => { await c.RevokeCredentialAsync(client.Id, client.CredentialId!.Value); return 0; });
        var tooLong = await Assert.ThrowsAsync<PlatformException>(() => WithAsync(setup, c => c.AddCredentialAsync(client.Id, "Forever", TimeSpan.FromDays(1000))));
        Assert.Contains(ApiCredentialErrors.Limit, tooLong.Message);
        Assert.NotNull((await WithAsync(setup, c => c.AddCredentialAsync(client.Id, "Replacement", TimeSpan.FromDays(30)))).Secret);
    }

    [Fact]
    public async Task Upgrading_keeps_the_single_secret_of_an_existing_client_as_its_Initial_credential()
    {
        await using var setup = await StartAsync();
        var clientId = $"legacy-{Guid.NewGuid():N}";
        Guid id;
        using (var scope = setup.Provider.CreateScope())
        {
            var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            var application = await applications.CreateAsync(new OpenIddictApplicationDescriptor
            {
                ClientId = clientId, ClientSecret = "legacy-secret-value", ClientType = OpenIddictConstants.ClientTypes.Confidential,
            });
            id = Guid.Parse((await applications.GetIdAsync(application))!);
            var db = scope.ServiceProvider.GetRequiredService<SecurityDbContext>();
            Assert.False(await db.ApiClientCredentials.AnyAsync(c => c.ApplicationId == id));
            await db.Database.ExecuteSqlRawAsync(DotFoundry.Security.Model.Migrations.ApiClientCredentials.CopySecretsSql);
            await db.Database.ExecuteSqlRawAsync(DotFoundry.Security.Model.Migrations.ApiClientCredentials.CopySecretsSql);
        }

        var initial = Assert.Single(await WithAsync(setup, c => c.CredentialsAsync(id)));
        Assert.Equal("Initial", initial.Name);
        Assert.Null(initial.ExpiresAt);
        Assert.Equal((true, initial.Id), await ValidateAsync(setup, clientId, "legacy-secret-value"));
    }

    [Fact]
    public async Task Tokens_issued_before_credentials_existed_only_check_the_client()
        => Assert.True(await new ActiveApiClients(null!).IsCredentialActiveAsync(null));

    [Fact]
    public async Task Administrators_are_told_once_when_a_platform_credential_is_about_to_expire()
    {
        await using var setup = await StartAsync();
        await InstanceEmailTests.ConfigureAsync(setup);
        var email = $"admin-{Guid.NewGuid():N}@example.com";
        using (var scope = setup.Provider.CreateScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<AppRole>>();
            if (!await roles.RoleExistsAsync(SecurityDefaults.AdministratorRole))
                InstanceEmailTests.Ok(await roles.CreateAsync(new AppRole { Name = SecurityDefaults.AdministratorRole }));
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var admin = new AppUser { UserName = email, Email = email, DisplayName = "Admin", Language = "en" };
            InstanceEmailTests.Ok(await users.CreateAsync(admin));
            InstanceEmailTests.Ok(await users.AddToRoleAsync(admin, SecurityDefaults.AdministratorRole));
        }
        var client = await CreateAsync(setup);
        // Other tests leave platform credentials that expire soon too: this one is told apart by its name.
        var name = $"Nightly export {Guid.NewGuid():N}";
        await WithAsync(setup, c => c.AddCredentialAsync(client.Id, name, TimeSpan.FromDays(10)));
        var notices = setup.Provider.GetRequiredService<ApiCredentialExpiryNotices>();

        Assert.True(await notices.SendAsync() >= 1);
        Assert.Equal(0, await notices.SendAsync());

        await using var context = await InstanceEmailTests.ControlAsync(setup);
        var sent = await context.Set<EmailOutboxEntry>().Where(e => e.AccountCode == SystemEmailService.AccountCode && e.To.Contains(email)).ToListAsync();
        var notice = Assert.Single(sent, e => e.Body.Contains(name));
        Assert.Contains("expires on", notice.Subject);
    }
}
