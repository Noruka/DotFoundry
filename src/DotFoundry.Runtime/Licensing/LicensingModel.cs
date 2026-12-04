using System.Text.Json;
using System.Text.Json.Serialization;
using DotFoundry.Licensing;

namespace DotFoundry.Runtime.Licensing;

/// <summary>
/// Licenciamiento de la plataforma (sección <c>DotFoundry:Licensing</c>, 24/11/2026). Solo tiene efecto si hay un licenciador
/// registrado (<see cref="ILicenseChecker"/>, el del Dynasoft Hub en <c>DotFoundry.Hub</c>); sin él, todo es libre.
/// </summary>
public sealed class LicensingOptions
{
    public const string Section = "DotFoundry:Licensing";

    /// <summary>
    /// El producto base de la plataforma: sin él vigente, el entorno se
    /// mantiene <see cref="GraceDays"/> días y después se borra (Shiruka, 24/11/2026). Vacío: no hay licencia base.
    /// </summary>
    public string? BaseProduct { get; set; }

    /// <summary>Días que se mantiene un entorno sin licencia base antes de borrarlo.</summary>
    public int GraceDays { get; set; } = 30;

    /// <summary>
    /// La funcionalidad del plan que dice que un producto se licencia por asiento: con ella, cada persona necesita su
    /// asiento del producto; sin ella, basta con la licencia del entorno.
    /// </summary>
    public string SeatsFeature { get; set; } = "seats-required";

    /// <summary>Hora UTC de la comprobación diaria de todos los entornos.</summary>
    public int CheckHourUtc { get; set; } = 4;
}

/// <summary>Un producto en la respuesta del licenciador: su estado en el entorno y lo que el plan contrata.</summary>
public sealed record LicensedProduct(
    string Product,
    LicenseStatus Status,
    DateTimeOffset? ValidUntil,
    int OfflineDays,
    IReadOnlyList<string> Modules,
    IReadOnlyList<string> Features,
    IReadOnlyDictionary<string, string> Limits)
{
    /// <summary>Días sin comunicar por defecto.</summary>
    public const int DefaultOfflineDays = 15;
}

/// <summary>Lo que se envía al licenciador de un entorno.</summary>
public sealed record LicenseCheckRequest(
    string EnvironmentName,
    string CustomerCode,
    Guid? OrganizationId,
    bool Sandbox,
    IReadOnlyList<LicenseCheckApp> Apps,
    int Companies);

/// <summary>Una extensión instalada en el entorno.</summary>
public sealed record LicenseCheckApp(string AppId, string Name, string Publisher, string Version, string? Product);

/// <summary>La respuesta del licenciador: los productos del entorno y el justificante firmado.</summary>
public sealed record LicenseCheckResult(Guid? OrganizationId, DateTimeOffset CheckedAt, IReadOnlyList<LicensedProduct> Products, string? Token);

/// <summary>El licenciador no respondió o rechazó la comprobación; el entorno sigue con la última respuesta válida.</summary>
public sealed class LicenseCheckException(string message, bool transient) : Exception(message)
{
    /// <summary>Un fallo pasajero (sin conexión, demasiadas peticiones): se reintenta en la siguiente pasada.</summary>
    public bool Transient { get; } = transient;
}

/// <summary>
/// El licenciador que emite y comprueba las licencias de los entornos (24/11/2026). El framework no conoce ninguno: el del
/// Dynasoft Hub lo registra <c>DotFoundry.Hub</c> solo con <c>DotFoundry:Identity:Mode = Hub</c>.
/// </summary>
public interface ILicenseChecker
{
    Task<LicenseCheckResult> CheckAsync(LicenseCheckRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Si quien actúa tiene asiento de un producto en una organización; sin licenciador, todos lo tienen.</summary>
public interface ISeatLicenses
{
    bool HasSeat(string product, Guid? organizationId);
}

/// <summary>Sin licenciamiento por asiento: todo el mundo tiene asiento.</summary>
public sealed class AllSeats : ISeatLicenses
{
    public bool HasSeat(string product, Guid? organizationId) => true;
}

/// <summary>La última comprobación de un entorno, ya leída.</summary>
public sealed record EnvironmentLicenseSnapshot(string EnvironmentName, DateTimeOffset? CheckedAt, Guid? OrganizationId, IReadOnlyList<LicensedProduct> Products, string? LastError)
{
    public static EnvironmentLicenseSnapshot Empty(string environment) => new(environment, null, null, [], null);

    /// <summary>Hasta cuándo dura el periodo de gracia sin licencia base; null si no está abierto.</summary>
    public DateTimeOffset? GraceUntil { get; init; }

    public LicensedProduct? Find(string product)
        => Products.FirstOrDefault(p => string.Equals(p.Product, product, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// El estado de un producto ahora: el que dio el licenciador, vencido si pasó su <c>ValidUntil</c> y sin licencia si
    /// pasaron sus días sin comunicar desde la última comprobación correcta.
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

/// <summary>Los productos en JSON, como se guardan en <c>dotfoundry_control.environment_license</c>.</summary>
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
