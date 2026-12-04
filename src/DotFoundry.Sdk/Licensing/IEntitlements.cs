using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Licensing;

/// <summary>
/// License status of an extension in the session's environment.
/// </summary>
public enum LicenseStatus
{
    /// <summary>The extension declares no product or licensing is off: free to use.</summary>
    [Style(FieldStyle.Standard)] NotRequired,
    /// <summary>Subscribed and paid.</summary>
    [Style(FieldStyle.Favorable)] Active,
    /// <summary>In a trial period, until <see cref="ExtensionLicense.ValidUntil"/>.</summary>
    [Style(FieldStyle.Ambiguous)] Trial,
    /// <summary>Free of charge, for example in a sandbox, until <see cref="ExtensionLicense.ValidUntil"/>.</summary>
    [Style(FieldStyle.Favorable)] Free,
    /// <summary>Not decided yet: there is no subscription or it is waiting for someone to activate it.</summary>
    [Style(FieldStyle.Ambiguous)] Pending,
    /// <summary>The trial or free period has ended.</summary>
    [Style(FieldStyle.Unfavorable)] Expired,
    /// <summary>The subscription was deactivated.</summary>
    [Style(FieldStyle.Unfavorable)] Blocked,
    /// <summary>
    /// No valid check: the product is missing from the response, or the allowed number of days without contacting the
    /// license server has passed.
    /// </summary>
    [Style(FieldStyle.Unfavorable)] Unlicensed,
}

/// <summary>
/// An extension's license in the session's environment. An unlicensed extension can be read but not changed
/// (<see cref="IsUsable"/>); without a seat, the person does not see it (<see cref="HasSeat"/>).
/// </summary>
public sealed record ExtensionLicense(
    string ExtensionId,
    string? Product,
    LicenseStatus Status,
    DateTimeOffset? ValidUntil,
    IReadOnlyCollection<string> Modules,
    IReadOnlyCollection<string> Features,
    IReadOnlyDictionary<string, string> Limits,
    bool HasSeat = true)
{
    /// <summary>
    /// Unlicensed because more days than allowed passed without contacting the license server, not because the product is missing.
    /// </summary>
    public bool Offline { get; init; }

    /// <summary>A free extension.</summary>
    public static ExtensionLicense Free(string extensionId) => new(extensionId, null, LicenseStatus.NotRequired, null, [], [], new Dictionary<string, string>());

    /// <summary>It can be worked with: not required, active, trial or free.</summary>
    public bool IsUsable => Status is LicenseStatus.NotRequired or LicenseStatus.Active or LicenseStatus.Trial or LicenseStatus.Free;

    /// <summary>A subscribed module (only with a usable license).</summary>
    public bool HasModule(string module) => IsUsable && Modules.Contains(module, StringComparer.OrdinalIgnoreCase);

    /// <summary>A subscribed feature (only with a usable license).</summary>
    public bool HasFeature(string feature) => IsUsable && Features.Contains(feature, StringComparer.OrdinalIgnoreCase);

    /// <summary>A numeric plan limit (documents per month, companies...); null if there is none or the license is not usable.</summary>
    public decimal? GetLimit(string limit) => IsUsable
        && Limits.FirstOrDefault(l => string.Equals(l.Key, limit, StringComparison.OrdinalIgnoreCase)).Value is { } text
        && decimal.TryParse(text, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
}

/// <summary>
/// What an extension can ask about its license. The platform already enforces the status on the extension's pages,
/// tables, reports and actions; this is for whatever depends on a module, a feature or a plan limit. Without active
/// licensing, everything is <see cref="LicenseStatus.NotRequired"/> and there are no limits.
/// </summary>
public interface IEntitlements
{
    /// <summary>Whether licensing is enabled in this installation.</summary>
    bool IsEnabled { get; }

    /// <summary>An extension's license (by id) in the session's environment, with the caller's seat.</summary>
    ExtensionLicense Of(string extensionId);

    bool HasModule(string extensionId, string module) => Of(extensionId).HasModule(module);

    bool HasFeature(string extensionId, string feature) => Of(extensionId).HasFeature(feature);

    decimal? GetLimit(string extensionId, string limit) => Of(extensionId).GetLimit(limit);
}

/// <summary>
/// Usage events for metering consumption (documents sent, pages printed...). With a license server that bills by usage
/// they are sent in the background and survive a restart; without one they are only logged. The platform adds the
/// environment, its type and the company.
/// </summary>
public interface IUsageEvents
{
    /// <param name="type">
    /// Event type: lowercase letters, digits, <c>.</c>, <c>_</c> and <c>-</c>, starting with the extension's product and a
    /// dot (<c>helpdesk.ticket.escalated</c>); otherwise <c>DF0337</c>. It is the type the product's metering declares.
    /// </param>
    /// <param name="properties">Event data (facts, not quantities); those the product declares count as consumption.</param>
    /// <param name="id">Stable id so the same event is not counted twice on retry; without it, every send counts.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    Task SendAsync(string type, IReadOnlyDictionary<string, object?> properties, string? id = null, CancellationToken cancellationToken = default);
}
