using System.Security.Claims;
using System.Text.Json;
using Dynasoft.Hub.Sdk;
using Dynasoft.Hub.Sdk.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Hub;
using DotFoundry.Licensing;
using DotFoundry.Runtime.Licensing;

namespace DotFoundry.Tests;

/// <summary>La integración con Dynasoft Hub (24/11/2026) con los dobles del SDK, sin red.</summary>
public class HubTests
{
    private static readonly FakeTimeProvider Clock = new(new DateTimeOffset(2026, 11, 24, 10, 0, 0, TimeSpan.Zero));

    private static LicenseCheckRequest Request() => new("production", "acme", Guid.NewGuid(), Sandbox: true,
        [new LicenseCheckApp("northwind.helpdesk", "Helpdesk", "Dynasoft", "1.2.0.0", "helpdesk")], Companies: 2);

    [Fact]
    public async Task The_heartbeat_sends_the_environment_and_maps_the_signed_answer()
    {
        var hub = new FakeHubLicensing("helpdesk", Clock).SetInstallation(HubProductStatus.Free, ["routing"], ["seats-required"], validUntil: Clock.GetUtcNow().AddDays(90));
        var checker = new HubLicenseChecker(hub, new HubSettings(), new LicensingOptions { BaseProduct = "dotfoundry" }, Clock);
        var result = await checker.CheckAsync(Request(), CancellationToken.None);

        var check = Assert.Single(hub.Checks);
        Assert.Equal("dotfoundry.environment", check.Type);
        Assert.Equal("production:20261124", check.Id);
        var sent = JsonSerializer.SerializeToElement(check.Properties);
        Assert.True(sent.GetProperty("sandbox").GetBoolean());
        Assert.Equal("northwind.helpdesk", sent.GetProperty("apps")[0].GetProperty("appId").GetString());

        var product = Assert.Single(result.Products);
        Assert.Equal(LicenseStatus.Free, product.Status);
        Assert.Contains("routing", product.Modules);
        Assert.Equal(Clock.GetUtcNow().AddDays(90), product.ValidUntil);
    }

    [Theory]
    [InlineData(HubProductStatus.Active, LicenseStatus.Active)]
    [InlineData(HubProductStatus.Trial, LicenseStatus.Trial)]
    [InlineData(HubProductStatus.Pending, LicenseStatus.Pending)]
    [InlineData(HubProductStatus.Expired, LicenseStatus.Expired)]
    [InlineData(HubProductStatus.Blocked, LicenseStatus.Blocked)]
    [InlineData(HubProductStatus.Unknown, LicenseStatus.Unlicensed)]
    public void Hub_statuses_map_to_platform_statuses(HubProductStatus hub, LicenseStatus platform)
        => Assert.Equal(platform, HubLicenseChecker.Map(hub));

    [Fact]
    public void The_token_gives_the_organizations_and_the_usable_seats_of_the_shadow_user()
    {
        var organization = Guid.NewGuid();
        var other = Guid.NewGuid();
        var hub = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(HubClaims.Subject, Guid.NewGuid().ToString()),
            new Claim(HubClaims.Organization, organization.ToString()),
            new Claim(HubClaims.OrganizationRole, "owner"),
            new Claim(HubClaims.Licenses, """[{"product":"helpdesk","status":"active"},{"product":"projects","status":"expired"}]"""),
            new Claim(HubClaims.Licenses, $$"""{"product":"crm","organizationId":"{{other}}"}"""),
        ], "hub"));
        Assert.Equal([$"{organization:D}|owner"], HubUsers.Organizations(hub));
        Assert.Equal([$"{organization:D}|helpdesk", $"{other:D}|crm"], HubUsers.Licenses(hub, Clock.GetUtcNow()));
    }

    [Fact]
    public void The_heartbeat_type_carries_the_base_product_unless_it_is_configured()
    {
        Assert.Equal("forge.environment", new HubLicenseChecker(new FakeHubLicensing("forge"), new HubSettings(), new LicensingOptions { BaseProduct = "forge" }, Clock).EventType);
        Assert.Equal("dotfoundry.environment", new HubLicenseChecker(new FakeHubLicensing("x"), new HubSettings(), new LicensingOptions(), Clock).EventType);
        Assert.Equal("legacy.environment", new HubLicenseChecker(new FakeHubLicensing("x"), new HubSettings { EnvironmentEventType = "legacy.environment" }, new LicensingOptions(), Clock).EventType);
    }

    [Theory]
    [InlineData("helpdesk.ticket.escalated", true)]
    [InlineData("helpdesk.ticket_escalated-2", true)]
    [InlineData("Helpdesk.ticket", false)]
    [InlineData("helpdesk ticket", false)]
    [InlineData("crm.document.sent", false)]
    [InlineData("helpdesk.", false)]
    [InlineData("helpdesk", false)]
    [InlineData("", false)]
    public void Usage_event_types_are_lowercase_and_start_with_a_product_of_the_environment(string type, bool valid)
    {
        var products = new[] { "helpdesk", "dotfoundry" };
        if (valid) UsageEventTypes.Check(type, products);
        else Assert.Contains(LicensingErrors.UsageEventType, Assert.Throws<DotFoundry.Tables.PlatformException>(() => UsageEventTypes.Check(type, products)).Message);
    }

    [Fact]
    public void The_hub_memberships_replace_the_token_organizations_with_their_role()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        Assert.Equal([$"{a:D}|owner", $"{b:D}|member"], HubOrganizations.Entries([new(a, "Acme", "Owner"), new(b, "Contoso", ""), new(a, "Acme", "owner")]));
    }

    /// <summary>
    /// Guía del Hub, B11: el host arranca con solo <c>Hub:ProductKey</c> y la credencial aunque el Discovery no responda, el
    /// producto base sale de la clave del producto y el client id de la web, sin Hub, no está (sin excepción).
    /// </summary>
    [Fact]
    public async Task The_hub_mode_starts_with_only_the_product_key_and_the_credential_and_no_reachable_hub()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DotFoundry:Identity:Mode"] = "Hub",
            ["Hub:ProductKey"] = "forge",
            ["Hub:DiscoveryUrl"] = "http://127.0.0.1:1",
            ["Hub:Credential:ClientId"] = "service",
            ["Hub:Credential:ClientSecret"] = "secret",
            ["ConnectionStrings:dotfoundry"] = "Host=127.0.0.1;Port=1",
        });
        var licensing = new LicensingOptions();
        builder.Services.AddSingleton(licensing);
        builder.Services.AddLogging();
        builder.AddDotFoundryHub();
        await using var provider = builder.Services.BuildServiceProvider();

        Assert.Equal("forge", licensing.BaseProduct);
        var hub = provider.GetRequiredService<IOptions<HubOptions>>().Value;
        Assert.Equal("forge", hub.ProductKey);
        Assert.Null(hub.HubUrl);
        Assert.Null(await provider.GetRequiredService<HubWebClient>().ClientIdAsync());
        Assert.Null(await provider.GetRequiredService<HubWebClient>().AudienceScopeAsync());
        Assert.Contains(hub.MissingSettings(), m => m.StartsWith("Hub:HubUrl", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_the_hub_mode_nothing_of_the_hub_is_registered()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.AddDotFoundryHub();
        Assert.DoesNotContain(builder.Services, d => d.ServiceType == typeof(HubSettings));
    }
}
