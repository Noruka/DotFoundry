using System.Text.Json;
using System.Text.Json.Serialization;
using DotFoundry.Licensing;

namespace DotFoundry.Runtime.Licensing;

/// <summary>
/// Platform licensing (section <c>DotFoundry:Licensing</c>). It only takes effect when a license checker is registered
/// (<see cref="ILicenseChecker"/>, the Dynasoft Hub one in <c>DotFoundry.Hub</c>); without one, everything is free.
/// </summary>
public sealed class LicensingOptions
{
    public const string Section = "DotFoundry:Licensing";

    /// <summary>
    /// The platform's base product: without it in effect, the environment is kept for <see cref="GraceDays"/> days and then
    /// deleted. Empty: there is no base license.
    /// </summary>
    public string? BaseProduct { get; set; }

    /// <summary>Days an environment without a base license is kept before it is deleted.</summary>
    public int GraceDays { get; set; } = 30;

    /// <summary>
    /// The plan feature stating that a product is licensed per seat: with it, each person needs their own seat for the
    /// product; without it, the environment's license is enough.
    /// </summary>
    public string SeatsFeature { get; set; } = "seats-required";

    /// <summary>UTC hour of the daily check of all environments.</summary>
    public int CheckHourUtc { get; set; } = 4;
}

/// <summary>A product in the license checker's response: its status in the environment and what the plan includes.</summary>
public sealed record LicensedProduct(
    string Product,
    LicenseStatus Status,
    DateTimeOffset? ValidUntil,
    int OfflineDays,
    IReadOnlyList<string> Modules,
    IReadOnlyList<string> Features,
    IReadOnlyDictionary<string, string> Limits)
{
    /// <summary>Default days allowed without contacting the license checker.</summary>
    public const int DefaultOfflineDays = 15;
}

/// <summary>What is sent to the license checker for an environment.</summary>
public sealed record LicenseCheckRequest(
    string EnvironmentName,
    string CustomerCode,
    Guid? OrganizationId,
    bool Sandbox,
    IReadOnlyList<LicenseCheckApp> Apps,
    int Companies);

/// <summary>An extension installed in the environment.</summary>
public sealed record LicenseCheckApp(string AppId, string Name, string Publisher, string Version, string? Product);

/// <summary>The license checker's response: the environment's products and the signed receipt.</summary>
public sealed record LicenseCheckResult(Guid? OrganizationId, DateTimeOffset CheckedAt, IReadOnlyList<LicensedProduct> Products, string? Token);

/// <summary>The license checker did not respond or rejected the check; the environment keeps the last valid response.</summary>
public sealed class LicenseCheckException(string message, bool transient) : Exception(message)
{
    /// <summary>A transient failure (no connection, too many requests): retried on the next pass.</summary>
    public bool Transient { get; } = transient;
}

/// <summary>
/// The license checker that issues and checks environment licenses. The framework knows none: <c>DotFoundry.Hub</c>
/// registers the Dynasoft Hub one, only with <c>DotFoundry:Identity:Mode = Hub</c>.
/// </summary>
public interface ILicenseChecker
{
    Task<LicenseCheckResult> CheckAsync(LicenseCheckRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Whether the acting user holds a seat for a product in an organization; without a license checker, everyone does.</summary>
public interface ISeatLicenses
{
    bool HasSeat(string product, Guid? organizationId);
}

/// <summary>No per-seat licensing: everyone has a seat.</summary>
public sealed class AllSeats : ISeatLicenses
{
    public bool HasSeat(string product, Guid? organizationId) => true;
}

/// <summary>An environment's last check, already parsed.</summary>
public sealed record EnvironmentLicenseSnapshot(string EnvironmentName, DateTimeOffset? CheckedAt, Guid? OrganizationId, IReadOnlyList<LicensedProduct> Products, string? LastError)
{
    public static EnvironmentLicenseSnapshot Empty(string environment) => new(environment, null, null, [], null);

    /// <summary>When the grace period without a base license ends; null if it is not open.</summary>
    public DateTimeOffset? GraceUntil { get; init; }

    public LicensedProduct? Find(string product)
        => Products.FirstOrDefault(p => string.Equals(p.Product, product, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A product's status now: the one the license checker gave, expired if its <c>ValidUntil</c> has passed, and
    /// unlicensed if its offline days have passed since the last successful check.
    /// </summary>
    public LicenseStatus StatusOf(string product, DateTimeOffset now)
    {
        if (Find(product) is not { } found || CheckedAt is not { } checkedAt)
            return LicenseStatus.Unlicensed;
        var usable = found.Status is LicenseStatus.Active or LicenseStatus.Trial or LicenseStatus.Free;
        if (usable && found.ValidUntil is { } until && now >= until)
            return LicenseStatus.Expired;
        if (usable && now >= checkedAt.AddDays(Math.Max(0, found.OfflineDays)))
            return LicenseStatus.Unlicensed;
        return found.Status;
    }
}

/// <summary>The products as JSON, as stored in <c>dotfoundry_control.environment_license</c>.</summary>
public static class LicensedProducts
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static string Serialize(IReadOnlyList<LicensedProduct> products) => JsonSerializer.Serialize(products, Json);

    public static IReadOnlyList<LicensedProduct> Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<LicensedProduct>>(json, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
