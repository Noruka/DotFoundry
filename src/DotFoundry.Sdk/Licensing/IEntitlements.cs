using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Licensing;

/// <summary>
/// Estado de la licencia de una extensión en el entorno de la sesión
/// (24/11/2026).
/// </summary>
public enum LicenseStatus
{
    /// <summary>La extensión no declara producto o no hay licenciamiento: se usa libremente.</summary>
    [Style(FieldStyle.Standard)] NotRequired,
    /// <summary>Contratada y pagada.</summary>
    [Style(FieldStyle.Favorable)] Active,
    /// <summary>En periodo de prueba, hasta <see cref="ExtensionLicense.ValidUntil"/>.</summary>
    [Style(FieldStyle.Ambiguous)] Trial,
    /// <summary>Gratis, por ejemplo en un sandbox, hasta <see cref="ExtensionLicense.ValidUntil"/>.</summary>
    [Style(FieldStyle.Favorable)] Free,
    /// <summary>Aún sin decidir: no hay suscripción o espera a que la active alguien.</summary>
    [Style(FieldStyle.Ambiguous)] Pending,
    /// <summary>La prueba o el periodo gratuito vencieron.</summary>
    [Style(FieldStyle.Unfavorable)] Expired,
    /// <summary>La suscripción se desactivó.</summary>
    [Style(FieldStyle.Unfavorable)] Blocked,
    /// <summary>
    /// Ninguna comprobación válida: el producto no viene en la respuesta, o pasaron los días que se permiten sin comunicar
    /// con el licenciador.
    /// </summary>
    [Style(FieldStyle.Unfavorable)] Unlicensed,
}

/// <summary>
/// La licencia de una extensión en el entorno de la sesión. Una extensión sin licencia se puede leer pero no cambiar
/// (<see cref="IsUsable"/>); sin asiento, la persona no la ve (<see cref="HasSeat"/>).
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
    /// Sin licencia porque pasaron más días de los permitidos sin comunicar con el licenciador, no porque falte el producto.
    /// </summary>
    public bool Offline { get; init; }

    /// <summary>Una extensión libre.</summary>
    public static ExtensionLicense Free(string extensionId) => new(extensionId, null, LicenseStatus.NotRequired, null, [], [], new Dictionary<string, string>());

    /// <summary>Se puede trabajar con ella: libre, activa, en prueba o gratuita.</summary>
    public bool IsUsable => Status is LicenseStatus.NotRequired or LicenseStatus.Active or LicenseStatus.Trial or LicenseStatus.Free;

    /// <summary>Un módulo contratado (solo con la licencia usable).</summary>
    public bool HasModule(string module) => IsUsable && Modules.Contains(module, StringComparer.OrdinalIgnoreCase);

    /// <summary>Una funcionalidad contratada (solo con la licencia usable).</summary>
    public bool HasFeature(string feature) => IsUsable && Features.Contains(feature, StringComparer.OrdinalIgnoreCase);

    /// <summary>Un límite numérico del plan (documentos al mes, empresas...); null si no lo hay o la licencia no se puede usar.</summary>
    public decimal? GetLimit(string limit) => IsUsable
        && Limits.FirstOrDefault(l => string.Equals(l.Key, limit, StringComparison.OrdinalIgnoreCase)).Value is { } text
        && decimal.TryParse(text, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
}

/// <summary>
/// Lo que una extensión puede preguntar de su licencia (24/11/2026). La plataforma ya aplica el estado sola a las
/// páginas, tablas, informes y acciones de la extensión; esto sirve para lo que dependa de un módulo, una funcionalidad o
/// un límite del plan. Sin licenciamiento activo, todo es <see cref="LicenseStatus.NotRequired"/> y no hay límites.
/// </summary>
public interface IEntitlements
{
    /// <summary>Si el licenciamiento está activo en esta instalación.</summary>
    bool IsEnabled { get; }

    /// <summary>La licencia de una extensión (por su id) en el entorno de la sesión, con el asiento de quien actúa.</summary>
    ExtensionLicense Of(string extensionId);

    bool HasModule(string extensionId, string module) => Of(extensionId).HasModule(module);

    bool HasFeature(string extensionId, string feature) => Of(extensionId).HasFeature(feature);

    decimal? GetLimit(string extensionId, string limit) => Of(extensionId).GetLimit(limit);
}

/// <summary>
/// Eventos de uso para medir consumos (documentos enviados, páginas impresas...), 24/11/2026. Con un licenciador que
/// factura por consumo se envían en segundo plano y sobreviven a un reinicio; sin él solo dejan traza. La plataforma
/// añade el entorno, su tipo y la empresa.
/// </summary>
public interface IUsageEvents
{
    /// <param name="type">
    /// Tipo del evento: minúsculas, dígitos, <c>.</c>, <c>_</c> y <c>-</c>, empezando por el producto de la extensión y un punto
    /// (<c>helpdesk.ticket.escalated</c>); si no, <c>DF0337</c>. Es el tipo que declara el consumo del producto.
    /// </param>
    /// <param name="properties">Datos del evento (hechos, no cantidades); cuentan como consumo los que declare el producto.</param>
    /// <param name="id">Id estable para no contar dos veces el mismo evento al reintentar; sin él, cada envío cuenta.</param>
    /// <param name="cancellationToken">Cancela el envío.</param>
    Task SendAsync(string type, IReadOnlyDictionary<string, object?> properties, string? id = null, CancellationToken cancellationToken = default);
}
