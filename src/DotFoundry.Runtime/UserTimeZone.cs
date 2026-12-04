using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime;

/// <summary>
/// La zona horaria con la que se cortan los días, semanas y meses para quien actúa (13/11/2026): la que eligió en
/// *My settings*; si no, la de su navegador (la fija la raíz de la aplicación al abrir el circuito); si no, la del entorno
/// (lo que corre sin navegador: jobs, API, correos); si no, <c>DotFoundry:TimeZone</c> de la plataforma; y si no, UTC. Las
/// fechas con hora se guardan siempre en UTC: la zona solo decide dónde empieza cada periodo.
/// </summary>
public sealed class UserTimeZone(EnvironmentAccessor environment, PlatformOptions options)
{
    /// <summary>La zona elegida por el usuario en *My settings* (identificador IANA), o null.</summary>
    public string? Preferred { get; set; }

    /// <summary>La zona del navegador (<c>Intl.DateTimeFormat().resolvedOptions().timeZone</c>), o null fuera de un circuito.</summary>
    public string? Browser { get; set; }

    /// <summary>La zona vigente según el orden de la clase.</summary>
    public TimeZoneInfo Current => Find(Preferred) ?? Find(Browser) ?? Find(EnvironmentZone()) ?? Find(options.TimeZone) ?? TimeZoneInfo.Utc;

    private string? EnvironmentZone()
    {
        try { return environment.Current.TimeZone; }
        catch (InvalidOperationException) { return null; } // Sin entornos cargados (herramientas, pruebas).
    }

    /// <summary>La zona con ese identificador (IANA o de Windows), o null si no existe en el sistema.</summary>
    public static TimeZoneInfo? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return TimeZoneInfo.TryFindSystemTimeZoneById(id.Trim(), out var zone) ? zone : null;
    }

    /// <summary>Las zonas que se ofrecen para elegir: las del sistema, por desfase y nombre.</summary>
    public static IReadOnlyList<TimeZoneInfo> All { get; } = [.. TimeZoneInfo.GetSystemTimeZones().Where(z => z.HasIanaId || z.Id == "UTC").OrderBy(z => z.BaseUtcOffset).ThenBy(z => z.Id, StringComparer.Ordinal)];
}
