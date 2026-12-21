using System.Net;
using System.Security.Claims;
using System.Web;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using DotFoundry.Security;
using DotFoundry.Security.Model;
using DotFoundry.Security.Services;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>The sign-in settings live in one row of the security schema: the tests that read or change it take turns.</summary>
[CollectionDefinition(Name)]
public sealed class SignInSettingsCollection
{
    public const string Name = "Sign-in settings";
}

public class ProviderSecondFactorTests
{
    private static ClaimsPrincipal Token(params string[] amr)
        => new(new ClaimsIdentity(amr.Select(a => new Claim("amr", a)).Prepend(new Claim("sub", "1")), "oidc"));

    [Fact]
    public void The_provider_token_needs_an_accepted_amr_only_when_required()
    {
        var settings = new SignInSettings();
        Assert.True(OidcSignIn.HasSecondFactor(Token("pwd"), settings));

        settings.RequireProviderMfa = true;
        Assert.False(OidcSignIn.HasSecondFactor(Token(), settings));
        Assert.False(OidcSignIn.HasSecondFactor(Token("pwd"), settings));
        Assert.True(OidcSignIn.HasSecondFactor(Token("pwd", "MFA"), settings));

        settings.AcceptedAmr = "hwk;face";
        Assert.False(OidcSignIn.HasSecondFactor(Token("pwd", "mfa"), settings));
        Assert.True(OidcSignIn.HasSecondFactor(Token("face"), settings));
    }

    [Fact]
    public void A_missing_second_factor_is_shown_on_the_sign_in_screen()
        => Assert.Contains(SignInSettingsErrors.ProviderMfaMissing, IdentityErrors.SignInErrors);
}

[Collection(SignInSettingsCollection.Name)]
public class SignInSettingsTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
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
    });

    private static SignInSettingsService Settings(InstanceEmailTests.Setup setup) => setup.Provider.GetRequiredService<SignInSettingsService>();

    [Fact]
    public async Task Settings_are_checked_and_stored_for_every_instance()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        var settings = Settings(setup);
        Assert.True((await settings.GetAsync()).AllowPasswordReset);

        var reset = await Assert.ThrowsAsync<FieldValidationException>(() => settings.SaveAsync(s => s.ResetLinkMinutes = 1));
        Assert.Equal(nameof(SignInSettings.ResetLinkMinutes), reset.FieldName);
        var welcome = await Assert.ThrowsAsync<FieldValidationException>(() => settings.SaveAsync(s => s.WelcomeLinkHours = 500));
        Assert.Equal(nameof(SignInSettings.WelcomeLinkHours), welcome.FieldName);
        var amr = await Assert.ThrowsAsync<FieldValidationException>(() => settings.SaveAsync(s => { s.RequireProviderMfa = true; s.AcceptedAmr = " , "; }));
        Assert.Equal(nameof(SignInSettings.AcceptedAmr), amr.FieldName);

        await settings.SaveAsync(s => { s.ResetLinkMinutes = 15; s.AllowPasskeys = false; s.AcceptedAmr = "mfa;otp  mfa"; });
        // Another node reads the stored row, not this node's cache.
        var other = new SignInSettingsService(setup.Provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
        var stored = await other.GetAsync();
        Assert.Equal(15, stored.ResetLinkMinutes);
        Assert.False(stored.AllowPasskeys);
        Assert.Equal("mfa, otp", stored.AcceptedAmr);
    }

    [Fact]
    public async Task Password_reset_can_be_turned_off_and_its_link_lasts_what_the_settings_say()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        await InstanceEmailTests.ConfigureAsync(setup);
        var email = $"settings-{Guid.NewGuid():N}@example.com";
        using (var scope = setup.Provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            InstanceEmailTests.Ok(await users.CreateAsync(new AppUser { UserName = email, Email = email }, "Old-password-1"));
        }

        await Settings(setup).SaveAsync(s => s.AllowPasswordReset = false);
        using (var scope = setup.Provider.CreateScope())
        {
            var recovery = scope.ServiceProvider.GetRequiredService<AccountRecovery>();
            Assert.False(await recovery.CanResetAsync());
            await recovery.RequestAsync(email, "10.2.2.2");
        }
        await setup.DispatchAsync();
        Assert.Empty(setup.Smtp.Messages);

        await Settings(setup).SaveAsync(s => { s.AllowPasswordReset = true; s.ResetLinkMinutes = 5; });
        using (var scope = setup.Provider.CreateScope())
        {
            var recovery = scope.ServiceProvider.GetRequiredService<AccountRecovery>();
            Assert.True(await recovery.CanResetAsync());
            await recovery.RequestAsync(email, "10.2.2.3");
        }
        await setup.DispatchAsync();
        var message = Assert.Single(setup.Smtp.Messages);
        Assert.Contains("5 minutes", message.HtmlBody);
        var href = System.Text.RegularExpressions.Regex.Match(message.HtmlBody ?? "", "href=\"(https://example.com/account/reset-password[^\"]+)\"").Groups[1].Value;
        var query = HttpUtility.ParseQueryString(new Uri(WebUtility.HtmlDecode(href)).Query);

        using (var scope = setup.Provider.CreateScope())
        {
            var recovery = scope.ServiceProvider.GetRequiredService<AccountRecovery>();
            Assert.NotNull(await recovery.ValidateAsync(query["user"], query["purpose"], query["token"]));
            setup.Clock.Advance(TimeSpan.FromMinutes(6));
            Assert.Null(await recovery.ValidateAsync(query["user"], query["purpose"], query["token"]));
        }
    }

    [Fact]
    public async Task Passkeys_turned_off_are_neither_offered_nor_accepted()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        await InstanceEmailTests.ConfigureAsync(setup);
        await Settings(setup).SaveAsync(s => s.AllowPasskeys = false);
        using var scope = setup.Provider.CreateScope();
        var passkeys = scope.ServiceProvider.GetRequiredService<AccountPasskeys>();
        Assert.False(await passkeys.IsAvailableAsync());
        var off = await Assert.ThrowsAsync<PlatformException>(() => passkeys.BeginSignInAsync(new Uri("https://example.com/")));
        Assert.Contains(PasskeyErrors.Limit, off.Message);
    }

    [Fact]
    public async Task Staff_without_two_step_verification_set_it_up_when_required()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        using var scope = setup.Provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<AppRole>>();
        var accounts = scope.ServiceProvider.GetRequiredService<AccountSecurity>();
        if (!await roles.RoleExistsAsync(SecurityDefaults.AdministratorRole))
            InstanceEmailTests.Ok(await roles.CreateAsync(new AppRole { Name = SecurityDefaults.AdministratorRole }));
        var adminEmail = $"staff-{Guid.NewGuid():N}@example.com";
        var userEmail = $"plain-{Guid.NewGuid():N}@example.com";
        InstanceEmailTests.Ok(await users.CreateAsync(new AppUser { UserName = adminEmail, Email = adminEmail }, "Some-password-1"));
        InstanceEmailTests.Ok(await users.CreateAsync(new AppUser { UserName = userEmail, Email = userEmail }, "Some-password-1"));
        var admin = (await users.FindByEmailAsync(adminEmail))!;
        var plain = (await users.FindByEmailAsync(userEmail))!;
        InstanceEmailTests.Ok(await users.AddToRoleAsync(admin, SecurityDefaults.AdministratorRole));

        var settings = new SignInSettings();
        Assert.False(await accounts.MustSetUpTwoFactorAsync(admin, settings));
        settings.RequireStaffTwoFactor = true;
        Assert.True(await accounts.MustSetUpTwoFactorAsync(admin, settings));
        Assert.False(await accounts.MustSetUpTwoFactorAsync(plain, settings));

        // The first code of the app turns it on, and then nothing more is asked.
        var (key, _) = await accounts.NewAuthenticatorAsync(admin, "Example");
        Assert.Null(await accounts.EnableTwoFactorAsync(admin, "000000"));
        var code = Totp(key.Replace(" ", string.Empty), setup.Clock.GetUtcNow());
        Assert.NotNull(await accounts.EnableTwoFactorAsync(admin, code));
        Assert.False(await accounts.MustSetUpTwoFactorAsync(admin, settings));
    }

    [Fact]
    public async Task Api_credentials_cannot_outlive_the_maximum_of_the_settings()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        await Settings(setup).SaveAsync(s => s.MaxCredentialDays = 90);
        using var scope = setup.Provider.CreateScope();
        var clients = scope.ServiceProvider.GetRequiredService<ApiClientService>();
        var client = await clients.CreateAsync($"Client {Guid.NewGuid():N}", [], createdBy: "owner@example.com");
        var first = Assert.Single(await clients.CredentialsAsync(client.Id));
        Assert.Equal(setup.Clock.GetUtcNow().AddDays(90), first.ExpiresAt);

        var tooLong = await Assert.ThrowsAsync<PlatformException>(() => clients.AddCredentialAsync(client.Id, "Long", TimeSpan.FromDays(365)));
        Assert.Contains(ApiCredentialErrors.Limit, tooLong.Message);
        await clients.AddCredentialAsync(client.Id, "Short", TimeSpan.FromDays(90));
    }

    /// <summary>RFC 6238 code for a base32 key at a given time (what an authenticator app shows).</summary>
    private static string Totp(string base32, DateTimeOffset at)
    {
        var key = Base32Decode(base32);
        var counter = BitConverter.GetBytes(at.ToUnixTimeSeconds() / 30);
        if (BitConverter.IsLittleEndian) Array.Reverse(counter);
        var hash = new System.Security.Cryptography.HMACSHA1(key).ComputeHash(counter);
        var offset = hash[^1] & 0x0f;
        var value = ((hash[offset] & 0x7f) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (value % 1_000_000).ToString("D6");
    }

    private static byte[] Base32Decode(string text)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = 0;
        var buffer = 0;
        var bytes = new List<byte>();
        foreach (var c in text.ToUpperInvariant().TrimEnd('='))
        {
            buffer = (buffer << 5) | alphabet.IndexOf(c);
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                bytes.Add((byte)(buffer >> bits));
            }
        }
        return [.. bytes];
    }
}
