using Microsoft.Extensions.Logging;
using DotFoundry.Extensions;
using DotFoundry.Licensing;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Licensing;

/// <summary>
/// The session's <see cref="IEntitlements"/>: an extension's license is that of its product
/// (<c>[Extension(LicenseProduct = …)]</c>) in the environment's last check, and the seat is the acting user's if the
/// plan is sold per seat (<see cref="LicensingOptions.SeatsFeature"/>). Without a license checker, everything is free.
/// </summary>
public sealed class Entitlements(EnvironmentAccessor session, LicensingState state, ISeatLicenses seats, LicensingOptions options, TimeProvider time) : IEntitlements
{
    private readonly Dictionary<string, ExtensionLicense> _byExtension = new(StringComparer.OrdinalIgnoreCase);

    public bool IsEnabled => state.Enabled;

    public ExtensionLicense Of(string extensionId)
    {
        if (!state.Enabled || session.Current.IsControlPlane)
            return ExtensionLicense.Free(extensionId);
        if (_byExtension.TryGetValue(extensionId, out var known))
            return known;
        var extension = session.Current.Models.Current.Extensions.FirstOrDefault(e => string.Equals(e.Id, extensionId, StringComparison.OrdinalIgnoreCase));
        var license = extension?.LicenseProduct is { } product ? Resolve(extensionId, product) : ExtensionLicense.Free(extensionId);
        _byExtension[extensionId] = license;
        return license;
    }

    private ExtensionLicense Resolve(string extensionId, string product)
    {
        var snapshot = state.License(session.Current.Name);
        var status = snapshot.StatusOf(product, time.GetUtcNow());
        var found = snapshot.Find(product);
        var organization = state.Customer(session.Current.CustomerCode)?.OrganizationId ?? snapshot.OrganizationId;
        var perSeat = found?.Features.Contains(options.SeatsFeature, StringComparer.OrdinalIgnoreCase) == true;
        return new ExtensionLicense(extensionId, product, status, found?.ValidUntil,
            found?.Modules ?? [], found?.Features ?? [], found?.Limits ?? new Dictionary<string, string>(),
            HasSeat: !perSeat || seats.HasSeat(product, organization))
        {
            Offline = status == LicenseStatus.Unlicensed && found is not null,
        };
    }
}

/// <summary>Without a license checker measuring consumption: usage events are only logged (with the same type rules).</summary>
public sealed class LoggedUsageEvents(ILogger<LoggedUsageEvents> logger, EnvironmentAccessor session, LicensingOptions options) : IUsageEvents
{
    public Task SendAsync(string type, IReadOnlyDictionary<string, object?> properties, string? id = null, CancellationToken cancellationToken = default)
    {
        UsageEventTypes.Check(type, session, options);
        logger.LogInformation("Usage event {Type} in {Environment} ({Count} properties).", type, session.Current.Name, properties.Count);
        return Task.CompletedTask;
    }
}

/// <summary>
/// The rules for a usage event type: lower case letters, digits, <c>.</c>, <c>_</c> and <c>-</c>, starting with the
/// product of an extension in the environment or the base product followed by a dot
/// (<c>helpdesk.ticket.escalated</c>). It is the same type the product's consumption declares; otherwise the event does
/// not count.
/// </summary>
public static class UsageEventTypes
{
    /// <summary>Maximum type length.</summary>
    public const int MaxLength = 200;

    /// <summary>Throws <c>DF0337</c> if the type is not valid in the session's environment.</summary>
    public static void Check(string type, EnvironmentAccessor session, LicensingOptions options)
    {
        IEnumerable<string> products = session.Current.IsControlPlane ? [] : session.Current.Models.Current.Extensions.Select(e => e.LicenseProduct).OfType<string>().ToList();
        Check(type, options.BaseProduct is { Length: > 0 } baseProduct ? products.Append(baseProduct) : products);
    }

    /// <summary>Throws <c>DF0337</c> if the type is malformed or does not start with one of the products.</summary>
    public static void Check(string type, IEnumerable<string> products)
    {
        if (!IsWellFormed(type))
            throw new PlatformException(Globalization.Translations.T("The usage event type '{0}' is not valid: use lowercase letters, digits, '.', '_' and '-'. ({1})", type ?? "", LicensingErrors.UsageEventType));
        if (!products.Any(p => type.StartsWith(p + ".", StringComparison.Ordinal) && type.Length > p.Length + 1))
            throw new PlatformException(Globalization.Translations.T("The usage event type '{0}' must start with the license product of its extension and a dot, for example '{1}'. ({2})",
                type, (products.FirstOrDefault() ?? "product") + ".document.sent", LicensingErrors.UsageEventType));
    }

    /// <summary>Whether the type contains only lower case letters, digits, <c>.</c>, <c>_</c> and <c>-</c>.</summary>
    public static bool IsWellFormed(string? type)
        => !string.IsNullOrEmpty(type) && type.Length <= MaxLength && type[0] is >= 'a' and <= 'z' or >= '0' and <= '9'
            && type.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-');
}
