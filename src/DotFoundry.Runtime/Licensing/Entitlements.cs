using Microsoft.Extensions.Logging;
using DotFoundry.Extensions;
using DotFoundry.Licensing;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Licensing;

/// <summary>
/// <see cref="IEntitlements"/> de la sesión (24/11/2026): la licencia de una extensión es la de su producto
/// (<c>[Extension(LicenseProduct = …)]</c>) en la última comprobación del entorno, y el asiento, el de quien actúa si el
/// plan se vende por asiento (<see cref="LicensingOptions.SeatsFeature"/>). Sin licenciador, todo es libre.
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

/// <summary>Sin licenciador que mida consumos: los eventos de uso solo dejan traza (con las mismas reglas de tipo).</summary>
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
/// Las reglas del tipo de un evento de uso (26/11/2026, guía del Hub): minúsculas, dígitos, <c>.</c>, <c>_</c> y <c>-</c>, y
/// empieza por el producto de una extensión del entorno o el producto base seguido de un punto
/// (<c>helpdesk.ticket.escalated</c>). Es el mismo tipo que declara el consumo del producto; si no, el evento no cuenta.
/// </summary>
public static class UsageEventTypes
{
    /// <summary>Longitud máxima del tipo.</summary>
    public const int MaxLength = 200;

    /// <summary>Lanza <c>DF0337</c> si el tipo no vale en el entorno de la sesión.</summary>
    public static void Check(string type, EnvironmentAccessor session, LicensingOptions options)
    {
        IEnumerable<string> products = session.Current.IsControlPlane ? [] : session.Current.Models.Current.Extensions.Select(e => e.LicenseProduct).OfType<string>().ToList();
        Check(type, options.BaseProduct is { Length: > 0 } baseProduct ? products.Append(baseProduct) : products);
    }

    /// <summary>Lanza <c>DF0337</c> si el tipo no tiene el formato o no empieza por uno de los productos.</summary>
    public static void Check(string type, IEnumerable<string> products)
    {
        if (!IsWellFormed(type))
            throw new PlatformException(Globalization.Translations.T("The usage event type '{0}' is not valid: use lowercase letters, digits, '.', '_' and '-'. ({1})", type ?? "", LicensingErrors.UsageEventType));
        if (!products.Any(p => type.StartsWith(p + ".", StringComparison.Ordinal) && type.Length > p.Length + 1))
            throw new PlatformException(Globalization.Translations.T("The usage event type '{0}' must start with the license product of its extension and a dot, for example '{1}'. ({2})",
                type, (products.FirstOrDefault() ?? "product") + ".document.sent", LicensingErrors.UsageEventType));
    }

    /// <summary>Si el tipo solo lleva minúsculas, dígitos, <c>.</c>, <c>_</c> y <c>-</c>.</summary>
    public static bool IsWellFormed(string? type)
        => !string.IsNullOrEmpty(type) && type.Length <= MaxLength && type[0] is >= 'a' and <= 'z' or >= '0' and <= '9'
            && type.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-');
}
