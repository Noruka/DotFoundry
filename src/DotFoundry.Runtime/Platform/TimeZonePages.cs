using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Platform;

/// <summary>
/// Una zona horaria del sistema (13/11/2026), para elegir la de un entorno o la de un usuario en *My settings*: el
/// identificador IANA (<c>Europe/Madrid</c>) y su nombre con el desfase actual.
/// </summary>
[Table("time_zone", Type = TableType.Virtual), Caption("Time Zone")]
public class PlatformTimeZone : TableEntity
{
    [Key, MaxLength(64), Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(200), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;
}

/// <summary>Las zonas horarias del sistema, por desfase (<see cref="UserTimeZone.All"/>). Las lee cualquiera.</summary>
public sealed class PlatformTimeZoneSource(TimeProvider time) : TableSource<PlatformTimeZone>
{
    public override Task<IReadOnlyList<PlatformTimeZone>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<PlatformTimeZone>>([.. UserTimeZone.All.Select(z => new PlatformTimeZone { Code = z.HasIanaId ? z.Id : "UTC", Name = Describe(z, time.GetUtcNow()) })]);

    /// <summary>«(UTC+01:00) Europe/Madrid»: el desfase de ahora (con el horario de verano) y el identificador.</summary>
    public static string Describe(TimeZoneInfo zone, DateTimeOffset now)
    {
        var offset = zone.GetUtcOffset(now);
        return $"(UTC{(offset < TimeSpan.Zero ? "-" : "+")}{offset:hh\\:mm}) {zone.Id}";
    }
}
