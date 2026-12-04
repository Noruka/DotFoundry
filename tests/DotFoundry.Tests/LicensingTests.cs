using System.Security.Claims;
using Acme.Customers;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Licensing;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.Licensing;
using DotFoundry.Security;
using DotFoundry.Security.Services;

namespace DotFoundry.Tests;

/// <summary>Licencias de las extensiones (24/11/2026): estados, periodo de gracia y su efecto en los permisos. Sin base de datos.</summary>
public class LicensingTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 10, 0, 0, TimeSpan.Zero);
    private static readonly MetadataModel Model = MetadataCompiler.Compile(typeof(Customer).Assembly);
    private static readonly MetadataModelProvider Models = new(Model);

    private static LicensedProduct Product(LicenseStatus status, DateTimeOffset? validUntil = null, int offlineDays = 15, params string[] features)
        => new("helpdesk", status, validUntil, offlineDays, ["routing"], features, new Dictionary<string, string> { ["documents"] = "500" });

    private static EnvironmentLicenseSnapshot Snapshot(DateTimeOffset checkedAt, params LicensedProduct[] products)
        => new("production", checkedAt, Guid.NewGuid(), products, null);

    [Fact]
    public void A_product_is_what_the_licensor_said_until_it_expires_or_goes_offline_too_long()
    {
        Assert.Equal(LicenseStatus.Active, Snapshot(Now.AddDays(-1), Product(LicenseStatus.Active)).StatusOf("helpdesk", Now));
        Assert.Equal(LicenseStatus.Trial, Snapshot(Now.AddDays(-1), Product(LicenseStatus.Trial, Now.AddDays(3))).StatusOf("HELPDESK", Now));
        Assert.Equal(LicenseStatus.Expired, Snapshot(Now.AddDays(-1), Product(LicenseStatus.Trial, Now.AddHours(-1))).StatusOf("helpdesk", Now));
        Assert.Equal(LicenseStatus.Unlicensed, Snapshot(Now.AddDays(-16), Product(LicenseStatus.Active)).StatusOf("helpdesk", Now));
        Assert.Equal(LicenseStatus.Unlicensed, Snapshot(Now, Product(LicenseStatus.Active)).StatusOf("other", Now));
        Assert.Equal(LicenseStatus.Unlicensed, EnvironmentLicenseSnapshot.Empty("production").StatusOf("helpdesk", Now));
        // Lo que no se puede usar no caduca por pasar días sin comunicar: sigue como lo dijo el licenciador.
        Assert.Equal(LicenseStatus.Blocked, Snapshot(Now.AddDays(-30), Product(LicenseStatus.Blocked)).StatusOf("helpdesk", Now));
    }

    [Fact]
    public void Products_survive_the_json_of_the_control_plane()
    {
        var products = new[] { Product(LicenseStatus.Free, Now.AddDays(90), 15, "seats-required") };
        var read = LicensedProducts.Deserialize(LicensedProducts.Serialize(products));
        var product = Assert.Single(read);
        Assert.Equal(LicenseStatus.Free, product.Status);
        Assert.Equal(Now.AddDays(90), product.ValidUntil);
        Assert.Contains("seats-required", product.Features);
        Assert.Equal("500", product.Limits["documents"]);
        Assert.Empty(LicensedProducts.Deserialize(null));
    }

    [Fact]
    public void Only_a_signed_expired_or_blocked_base_license_opens_the_grace_period()
    {
        Assert.Equal(Now.AddDays(30), LicenseHeartbeat.GraceUntil(null, LicenseStatus.Expired, Now, 30));
        Assert.Equal(Now.AddDays(30), LicenseHeartbeat.GraceUntil(null, LicenseStatus.Blocked, Now, 30));
        // Ya abierto, no se alarga.
        Assert.Equal(Now.AddDays(2), LicenseHeartbeat.GraceUntil(Now.AddDays(2), LicenseStatus.Expired, Now, 30));
        // Renovada, se cierra.
        Assert.Null(LicenseHeartbeat.GraceUntil(Now.AddDays(2), LicenseStatus.Active, Now, 30));
        Assert.Null(LicenseHeartbeat.GraceUntil(Now.AddDays(2), LicenseStatus.Trial, Now, 30));
        // Pendiente o sin licencia base en la respuesta: no cambia nada.
        Assert.Null(LicenseHeartbeat.GraceUntil(null, LicenseStatus.Pending, Now, 30));
        Assert.Null(LicenseHeartbeat.GraceUntil(null, null, Now, 30));
        Assert.Equal(Now, LicenseHeartbeat.GraceUntil(Now, LicenseStatus.Pending, Now, 30));
    }

    [Fact]
    public void A_license_gives_modules_features_and_limits_only_while_it_is_usable()
    {
        var active = new ExtensionLicense("northwind.helpdesk", "helpdesk", LicenseStatus.Active, null, ["routing"], ["ocr"], new Dictionary<string, string> { ["documents"] = "1,500.5" });
        Assert.True(active.IsUsable);
        Assert.True(active.HasModule("ROUTING"));
        Assert.True(active.HasFeature("ocr"));
        Assert.Equal(1500.5m, active.GetLimit("documents"));
        Assert.Null(active.GetLimit("users"));
        var expired = active with { Status = LicenseStatus.Expired };
        Assert.False(expired.IsUsable);
        Assert.False(expired.HasModule("routing"));
        Assert.Null(expired.GetLimit("documents"));
        Assert.True(ExtensionLicense.Free("x").IsUsable);
    }

    [Fact]
    public async Task Without_a_usable_license_an_extension_is_read_only_and_without_a_seat_it_is_hidden()
    {
        var page = Model.FindPage(typeof(CustomerList).FullName!)!;
        var action = page.Actions.First();
        var user = new Person();

        var usable = PrincipalPermissions.For(EffectivePermissions.Super, Models, user, new Fixed(LicenseStatus.Trial, seat: true));
        Assert.True(usable.Can(typeof(Customer), TablePermission.Modify));
        Assert.True(usable.CanRun(typeof(CustomerList)));
        Assert.True(await new PermissionActionAuthorizer(usable, Models).IsAllowedAsync(page, action, user));

        var expired = PrincipalPermissions.For(EffectivePermissions.Super, Models, user, new Fixed(LicenseStatus.Expired, seat: true));
        Assert.True(expired.Can(typeof(Customer), TablePermission.Read));
        Assert.False(expired.Can(typeof(Customer), TablePermission.Insert));
        Assert.False(expired.Can(typeof(Customer), TablePermission.Read | TablePermission.Modify));
        Assert.False(expired.CanTable("acme_customers.customer", TablePermission.Delete));
        Assert.True(expired.CanRun(typeof(CustomerList)));
        Assert.False(await new PermissionActionAuthorizer(expired, Models).IsAllowedAsync(page, action, user));

        var noSeat = PrincipalPermissions.For(EffectivePermissions.Super, Models, user, new Fixed(LicenseStatus.Active, seat: false));
        Assert.False(noSeat.Can(typeof(Customer), TablePermission.Read));
        Assert.False(noSeat.CanRun(typeof(CustomerList)));

        // Sin licenciamiento, lo que digan los roles.
        var off = PrincipalPermissions.For(EffectivePermissions.Super, Models, user, new Fixed(LicenseStatus.Expired, seat: false, enabled: false));
        Assert.True(off.Can(typeof(Customer), TablePermission.Delete));
    }

    [Fact]
    public void Membership_and_seats_come_from_the_claims_of_the_external_identity()
    {
        var organization = Guid.NewGuid();
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(LicensingClaims.Organization, $"{organization}|admin"),
            new Claim(LicensingClaims.License, $"{organization}|helpdesk"),
        ], "test"));
        Assert.Equal([(organization, "admin")], LicensingClaims.Organizations(principal).ToList());
        Assert.True(LicensingClaims.HasSeat(principal, "HELPDESK", organization));
        Assert.True(LicensingClaims.HasSeat(principal, "helpdesk", null));
        Assert.False(LicensingClaims.HasSeat(principal, "helpdesk", Guid.NewGuid()));
        Assert.False(LicensingClaims.HasSeat(principal, "crm", organization));
    }

    [Fact]
    public void Denials_say_why_with_their_code()
    {
        var license = new ExtensionLicense("northwind.helpdesk", "helpdesk", LicenseStatus.Expired, null, [], [], new Dictionary<string, string>());
        Assert.Contains(LicensingErrors.NotLicensed, LicensingErrors.Explain(license, "Helpdesk"));
        Assert.Contains(LicensingErrors.Offline, LicensingErrors.Explain(license with { Status = LicenseStatus.Unlicensed, Offline = true }, "Helpdesk"));
        Assert.Contains(LicensingErrors.NoSeat, LicensingErrors.Explain(license with { Status = LicenseStatus.Active, HasSeat = false }, "Helpdesk"));
        Assert.Null(LicensingErrors.Explain(license with { Status = LicenseStatus.Trial }, "Helpdesk"));

        var user = new Person();
        var expired = PrincipalPermissions.For(EffectivePermissions.Super, Models, user, new Fixed(LicenseStatus.Expired, seat: true));
        var denied = Assert.Throws<PermissionDeniedException>(() => expired.Require(typeof(Customer), TablePermission.Modify));
        Assert.Contains(LicensingErrors.NotLicensed, denied.Message);
    }

    private sealed class Fixed(LicenseStatus status, bool seat, bool enabled = true) : IEntitlements
    {
        public bool IsEnabled => enabled;
        public ExtensionLicense Of(string extensionId) => new(extensionId, "helpdesk", status, null, [], [], new Dictionary<string, string>(), seat);
    }

    private sealed class Person : ICurrentUser
    {
        public Guid UserId => Guid.NewGuid();
        public string DisplayName => "Person";
        public ClaimsPrincipal Principal { get; } = new(new ClaimsIdentity([new Claim("sub", "1")], "test"));
        public IReadOnlyCollection<string> Roles => ["SUPER"];
        public string? UserCode => null;
    }
}
