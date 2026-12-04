using Dynasoft.Hub.Sdk;
using DotFoundry.Licensing;
using DotFoundry.Runtime.Licensing;

namespace DotFoundry.Hub;

/// <summary>
/// The DotFoundry licensor backed by the Hub: each environment is an installation that sends the
/// <see cref="EventType"/> event (<c>{base product}.environment</c>, prefixed with the product as the Hub guide requires) with
/// its extensions, and the Hub answers with the products and their signed status.
/// </summary>
public sealed class HubLicenseChecker(IHubLicensing licensing, HubSettings settings, LicensingOptions options, TimeProvider time) : ILicenseChecker
{
    /// <summary>The heartbeat event type.</summary>
    public string EventType => settings.EventTypeFor(string.IsNullOrWhiteSpace(options.BaseProduct) ? HubSettings.DefaultProduct : options.BaseProduct);

    public async Task<LicenseCheckResult> CheckAsync(LicenseCheckRequest request, CancellationToken cancellationToken)
    {
        var result = await licensing.CheckInstallationAsync(EventType, Properties(request), id: $"{request.EnvironmentName}:{DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime):yyyyMMdd}", cancellationToken: cancellationToken);
        if (!result.Succeeded)
            throw new LicenseCheckException(result.Message ?? result.ToString(), result.IsTransient);
        return Map(result.Value);
    }

    /// <summary>What is sent when checking the license.</summary>
    public static object Properties(LicenseCheckRequest request) => new
    {
        environment = request.EnvironmentName,
        customer = request.CustomerCode,
        organizationId = request.OrganizationId,
        sandbox = request.Sandbox,
        companies = request.Companies,
        apps = request.Apps.Select(a => new { appId = a.AppId, name = a.Name, publisher = a.Publisher, version = a.Version, product = a.Product }).ToList(),
    };

    public static LicenseCheckResult Map(HubLicense license) => new(
        license.OrganizationId,
        license.IssuedAt,
        [.. license.Products.Select(p => new LicensedProduct(p.Product, Map(p.Status), p.ValidUntil, p.OfflineDays, p.Modules, p.Features, p.Limits))],
        license.Token);

    public static LicenseStatus Map(HubProductStatus status) => status switch
    {
        HubProductStatus.Active => LicenseStatus.Active,
        HubProductStatus.Trial => LicenseStatus.Trial,
        HubProductStatus.Free => LicenseStatus.Free,
        HubProductStatus.Pending => LicenseStatus.Pending,
        HubProductStatus.Expired => LicenseStatus.Expired,
        HubProductStatus.Blocked => LicenseStatus.Blocked,
        _ => LicenseStatus.Unlicensed,
    };
}
