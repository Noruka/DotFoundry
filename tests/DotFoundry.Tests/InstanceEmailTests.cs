using System.Net;
using System.Web;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Runtime.Email;
using DotFoundry.Security;
using DotFoundry.Security.Model;
using DotFoundry.Security.Services;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

public class SystemEmailRendererTests
{
    private static readonly Dictionary<string, string?> Values = new(StringComparer.Ordinal)
    {
        ["UserName"] = "<b>Eve</b> **bold** [x](javascript:alert(1))",
        ["Link"] = "https://example.com/account/reset-password?user=1&token=a+b",
        ["InstanceName"] = "Acme",
    };

    [Fact]
    public void Values_are_escaped_and_cannot_add_markup_or_links()
    {
        var html = SystemEmailRenderer.Html("Hello {{UserName}}", Values, "Acme", "#336699", "Footer");
        Assert.DoesNotContain("<b>Eve", html);
        Assert.Contains("&lt;b&gt;Eve", html);
        Assert.DoesNotContain("<strong>bold", html);
        Assert.DoesNotContain("javascript:", html.Replace("[x](javascript:alert(1))", ""), StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"javascript", html);
    }

    [Fact]
    public void A_paragraph_with_only_a_link_is_a_button_and_markdown_is_drawn()
    {
        var html = SystemEmailRenderer.Html("**Hi** *there*\n\n[Choose a new password]({{Link}})\n\n- one\n- two", Values, "Acme", "#336699", "Footer");
        Assert.Contains("<strong>Hi</strong>", html);
        Assert.Contains("<em>there</em>", html);
        Assert.Contains("href=\"https://example.com/account/reset-password?user=1&amp;token=a+b\"", html);
        Assert.Contains("display:inline-block;background:#336699", html);
        Assert.Contains("<li", html);
        Assert.Contains("Acme", html);
        Assert.Contains("Footer", html);
    }

    [Fact]
    public void Links_other_than_web_or_mail_stay_text()
    {
        var html = SystemEmailRenderer.Html("[click](javascript:alert(1)) and [mail](mailto:help@example.com)", Values, "Acme", "#000000", "");
        Assert.DoesNotContain("href=\"javascript", html);
        Assert.Contains("href=\"mailto:help@example.com\"", html);
    }

    [Fact]
    public void Subjects_are_plain_text_and_placeholders_are_listed()
    {
        Assert.Equal("Reset your Acme password", SystemEmailRenderer.Subject("Reset your {{InstanceName}} password", Values));
        Assert.Equal(["InstanceName", "Link"], SystemEmailRenderer.PlaceholdersOf("{{InstanceName}} {{ Link }} {{InstanceName}}"));
    }

    [Fact]
    public void Templates_only_accept_their_own_placeholders()
    {
        var reset = AccountEmails.Templates().Single(t => t.Code == AccountEmails.PasswordReset);
        SystemEmailService.Validate(reset, "{{InstanceName}}", "{{UserName}} {{Link}} {{ExpiresInMinutes}}");
        var unknown = Assert.Throws<FieldValidationException>(() => SystemEmailService.Validate(reset, "Hi", "{{InvitedBy}}"));
        Assert.Contains(SystemEmailErrors.InvalidTemplate, unknown.Message);
        var empty = Assert.Throws<FieldValidationException>(() => SystemEmailService.Validate(reset, " ", "x"));
        Assert.Contains(SystemEmailErrors.InvalidTemplate, empty.Message);
    }

    [Fact]
    public void Built_in_texts_come_in_the_recipient_language()
    {
        var reset = AccountEmails.Templates().Single(t => t.Code == AccountEmails.PasswordReset);
        Assert.Equal("Reset your {{InstanceName}} password", SystemEmailService.BuiltIn(reset, "en").Subject);
        Assert.Equal("Restablece tu contraseña de {{InstanceName}}", SystemEmailService.BuiltIn(reset, "es-ES").Subject);
        Assert.Equal("en", SystemEmailService.Language("xx"));
    }

    [Fact]
    public void Recovery_requests_are_limited_per_address_and_per_ip()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var throttle = new RecoveryThrottle(clock);
        for (var i = 0; i < RecoveryThrottle.PerAddress; i++)
            Assert.True(throttle.TryRequest("Ana@example.com", "10.0.0." + i));
        Assert.False(throttle.TryRequest("ana@example.com", "10.0.0.99"));
        clock.Advance(RecoveryThrottle.Window + TimeSpan.FromSeconds(1));
        Assert.True(throttle.TryRequest("ana@example.com", "10.0.0.99"));
    }
}

/// <summary>The instance email in the control plane and the password links that use it.</summary>
[Collection(SignInSettingsCollection.Name)]
public class InstanceEmailTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    internal sealed record Setup(ServiceProvider Provider, FakeTimeProvider Clock, FakeSmtpServer Smtp) : IAsyncDisposable
    {
        public SystemEmailService Emails => Provider.GetRequiredService<SystemEmailService>();

        public Task<EmailDispatchResult> DispatchAsync() => Provider.GetRequiredService<EmailDispatcher>().RunOnceAsync();

        public async ValueTask DisposeAsync()
        {
            await Smtp.DisposeAsync();
            await Provider.DisposeAsync();
        }
    }

    private Task<Setup> StartAsync() => StartAsync(pg);

    /// <summary>The platform with the instance email, local accounts, recovery and passkeys, on a clean instance email.</summary>
    internal static async Task<Setup> StartAsync(PostgresFixture pg, Action<IServiceCollection>? more = null)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        var provider = PlatformServices.Build(pg, clock, services =>
        {
            services.AddSingleton(new DotFoundry.Runtime.PublicAddressOptions(new Uri("https://example.com/")));
            services.AddSingleton<SystemEmailService>();
            foreach (var template in AccountEmails.Templates())
                services.AddSingleton(template);
            services.AddDbContext<SecurityDbContext>(options => options.UseNpgsql(pg.ConnectionString, n => n.MigrationsHistoryTable("__migrations", SecurityDefaults.Schema)).UseOpenIddict<Guid>());
            services.AddIdentityCore<AppUser>(o => { o.Password.RequiredLength = 8; o.Password.RequireNonAlphanumeric = false; o.Password.RequireUppercase = false; o.Password.RequireLowercase = false; o.Password.RequireDigit = false; })
                .AddRoles<AppRole>().AddEntityFrameworkStores<SecurityDbContext>()
                .AddDefaultTokenProviders()
                .AddTokenProvider<WelcomeTokenProvider>(WelcomeTokenProvider.ProviderName);
            services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = AccountRecovery.MaxResetLifetime);
            services.AddSingleton<SignInSettingsService>();
            services.AddSingleton(new PlatformIdentityOptions());
            services.AddSingleton<RecoveryThrottle>();
            services.AddScoped<AccountSecurity>();
            services.AddScoped<AccountRecovery>();
            services.AddSingleton(AccountPasskeys.Template());
            services.Configure<IdentityPasskeyOptions>(AccountPasskeys.Configure);
            services.AddScoped<IPasskeyHandler<AppUser>, PasskeyHandler<AppUser>>();
            services.AddScoped<AccountPasskeys>();
            more?.Invoke(services);
        });
        await PlatformServices.StartAsync(provider);
        using (var scope = provider.CreateScope())
        {
            var security = scope.ServiceProvider.GetRequiredService<SecurityDbContext>();
            await security.Database.MigrateAsync();
            await security.SignInSettings.ExecuteDeleteAsync();
        }
        var setup = new Setup(provider, clock, new FakeSmtpServer());
        await using var context = await ControlAsync(setup);
        await context.Set<EmailOutboxEntry>().Where(e => e.AccountCode == SystemEmailService.AccountCode).ExecuteDeleteAsync();
        await context.Set<EmailAccount>().Where(a => a.Code == SystemEmailService.AccountCode).ExecuteDeleteAsync();
        await context.Set<SystemEmailTemplate>().ExecuteDeleteAsync();
        return setup;
    }

    internal static async Task<PlatformDbContext> ControlAsync(Setup setup)
    {
        var registry = setup.Provider.GetRequiredService<DotFoundry.Runtime.Environments.EnvironmentRegistry>();
        var scope = registry.ControlPlane.CreateScope(setup.Provider.GetRequiredService<IServiceScopeFactory>());
        return await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
    }

    internal static void Ok(IdentityResult result) => Assert.True(result.Succeeded, string.Join(" ", result.Errors.Select(e => e.Description)));

    internal static Task ConfigureAsync(Setup setup) => setup.Emails.SaveSettingsAsync((account, _) =>
    {
        account.Enabled = true;
        account.Connector = EmailConnector.Smtp;
        account.FromAddress = "noreply@example.com";
        account.FromName = "Acme";
        account.SmtpHost = "127.0.0.1";
        account.SmtpPort = setup.Smtp.Port;
        account.SmtpSecurity = SmtpSecurity.None;
    });

    [Fact]
    public async Task System_emails_go_out_through_the_instance_account_with_staff_templates()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        var recipient = new SystemEmailRecipient("ana@example.com", "Ana", "en");
        var values = new Dictionary<string, string?> { ["Link"] = "https://example.com/x", ["ExpiresInMinutes"] = "30" };

        // Without the instance account nothing is queued.
        Assert.False(await setup.Emails.IsConfiguredAsync());
        var missing = await Assert.ThrowsAsync<EmailException>(() => setup.Emails.SendAsync(AccountEmails.PasswordReset, recipient, values));
        Assert.Equal(SystemEmailErrors.NotConfigured, missing.Code);
        await Assert.ThrowsAsync<FieldValidationException>(() => setup.Emails.SaveSettingsAsync((a, _) => a.FromAddress = "not an address"));

        await ConfigureAsync(setup);
        Assert.True(await setup.Emails.IsConfiguredAsync());

        // Staff's version for English; Spanish keeps the built-in translation.
        await Assert.ThrowsAsync<FieldValidationException>(() => setup.Emails.SaveAsync(AccountEmails.PasswordReset, "en", "Hi", "{{Unknown}}"));
        await setup.Emails.SaveAsync(AccountEmails.PasswordReset, "en", "Acme: {{InstanceName}} reset", "Dear {{UserName}},\n\n[Go]({{Link}})");
        var texts = await setup.Emails.ListAsync();
        Assert.True(texts.Single(t => t.Template.Code == AccountEmails.PasswordReset && t.Language == "en").Customized);
        Assert.False(texts.Single(t => t.Template.Code == AccountEmails.PasswordReset && t.Language == "es").Customized);

        await setup.Emails.SendAsync(AccountEmails.PasswordReset, recipient, values);
        await setup.Emails.SendAsync(AccountEmails.PasswordReset, new SystemEmailRecipient("bea@example.com", "Bea", "es"), values);
        await setup.DispatchAsync();

        Assert.Equal(2, setup.Smtp.Messages.Count);
        var english = setup.Smtp.Messages.Single(m => m.To.Mailboxes.Single().Address == "ana@example.com");
        Assert.EndsWith(" reset", english.Subject);
        Assert.Contains("Dear Ana", english.HtmlBody);
        Assert.Contains("href=\"https://example.com/x\"", english.HtmlBody);
        Assert.Equal("noreply@example.com", english.From.Mailboxes.Single().Address);
        var spanish = setup.Smtp.Messages.Single(m => m.To.Mailboxes.Single().Address == "bea@example.com");
        Assert.StartsWith("Restablece tu contraseña de ", spanish.Subject);
        Assert.All(await setup.Emails.OutboxAsync(), e => Assert.Equal(EmailStatus.Sent, e.Status));

        // Restoring goes back to the built-in text.
        await setup.Emails.RestoreAsync(AccountEmails.PasswordReset, "en");
        Assert.False((await setup.Emails.TextAsync(AccountEmails.PasswordReset, "en")).Customized);
    }

    [Fact]
    public async Task A_reset_link_sets_the_password_once_and_unknown_addresses_get_nothing()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        await ConfigureAsync(setup);
        var email = $"reset-{Guid.NewGuid():N}@example.com";
        using (var scope = setup.Provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            Ok(await users.CreateAsync(new AppUser { UserName = email, Email = email, DisplayName = "Reset User" }, "Old-password-1"));
            var user = (await users.FindByEmailAsync(email))!;
            Ok(await users.SetLockoutEndDateAsync(user, setup.Clock.GetUtcNow().AddMinutes(10)));

            var recovery = scope.ServiceProvider.GetRequiredService<AccountRecovery>();
            Assert.True(await recovery.IsAvailableAsync());
            await recovery.RequestAsync("nobody@example.com", "10.1.1.1");
            await recovery.RequestAsync(email, "10.1.1.1");
        }
        await setup.DispatchAsync();

        var message = Assert.Single(setup.Smtp.Messages);
        Assert.Equal(email, message.To.Mailboxes.Single().Address);
        var href = System.Text.RegularExpressions.Regex.Match(message.HtmlBody ?? "", "href=\"(https://example.com/account/reset-password[^\"]+)\"").Groups[1].Value;
        var query = HttpUtility.ParseQueryString(new Uri(WebUtility.HtmlDecode(href)).Query);

        using (var scope = setup.Provider.CreateScope())
        {
            var recovery = scope.ServiceProvider.GetRequiredService<AccountRecovery>();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            Assert.Null(await recovery.ValidateAsync(query["user"], query["purpose"], query["token"] + "x"));
            var user = await recovery.ValidateAsync(query["user"], query["purpose"], query["token"]);
            Assert.NotNull(user);
            Assert.True((await recovery.CompleteAsync(user, query["purpose"], query["token"], "New-password-1")).Succeeded);

            user = (await users.FindByEmailAsync(email))!;
            Assert.True(await users.CheckPasswordAsync(user, "New-password-1"));
            Assert.False(await users.IsLockedOutAsync(user));
            Assert.True(user.EmailConfirmed);
            // The link worked once: the password changed the security stamp.
            Assert.Null(await recovery.ValidateAsync(query["user"], query["purpose"], query["token"]));
            var again = await recovery.CompleteAsync(user, query["purpose"], query["token"], "Another-password-1");
            Assert.Equal(AccountRecoveryErrors.LinkInvalid, Assert.Single(again.Errors).Code);
        }
        await setup.DispatchAsync();
        Assert.Equal(2, setup.Smtp.Messages.Count);
        Assert.Contains(setup.Smtp.Messages, m => m.Subject?.Contains("was changed") == true);
    }

    [Fact]
    public async Task A_new_user_without_password_gets_a_welcome_link()
    {
        pg.SkipIfUnavailable();
        await using var setup = await StartAsync();
        var email = $"welcome-{Guid.NewGuid():N}@example.com";
        using var scope = setup.Provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var recovery = scope.ServiceProvider.GetRequiredService<AccountRecovery>();
        Ok(await users.CreateAsync(new AppUser { UserName = email, Email = email, DisplayName = "New User" }));
        var user = (await users.FindByEmailAsync(email))!;

        // Without the instance account the user is created and nothing is sent.
        Assert.False(await recovery.SendWelcomeAsync(user, "Admin"));
        await ConfigureAsync(setup);
        Assert.True(await recovery.SendWelcomeAsync(user, "Admin"));
        await setup.DispatchAsync();

        var message = Assert.Single(setup.Smtp.Messages);
        Assert.Contains("Admin created an account for you", message.HtmlBody);
        var href = System.Text.RegularExpressions.Regex.Match(message.HtmlBody ?? "", "href=\"(https://example.com/account/reset-password[^\"]+)\"").Groups[1].Value;
        var query = HttpUtility.ParseQueryString(new Uri(WebUtility.HtmlDecode(href)).Query);
        Assert.Equal(AccountRecovery.WelcomePurpose, query["purpose"]);
        // A welcome token is not a reset token.
        Assert.Null(await recovery.ValidateAsync(query["user"], AccountRecovery.ResetPurpose, query["token"]));
        Assert.True((await recovery.CompleteAsync(user, query["purpose"], query["token"], "Chosen-password-1")).Succeeded);
    }
}
