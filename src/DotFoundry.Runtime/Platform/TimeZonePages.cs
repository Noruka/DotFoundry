using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Platform;

/// <summary>
/// A system time zone, used to pick an environment's or a user's zone in *My settings*: the IANA identifier
/// (<c>Europe/Madrid</c>) and its name with the current offset.
/// </summary>
[Table("time_zone", Type = TableType.Virtual), Caption("Time Zone")]
public class PlatformTimeZone : TableEntity
{
    [Key, MaxLength(64), Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(200), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;
}

/// <summary>The system time zones, by offset (<see cref="UserTimeZone.All"/>). Readable by anyone.</summary>
public sealed class PlatformTimeZoneSource(TimeProvider time) : TableSource<PlatformTimeZone>
{
    public override Task<IReadOnlyList<PlatformTimeZone>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<PlatformTimeZone>>([.. UserTimeZone.All.Select(z => new PlatformTimeZone { Code = z.HasIanaId ? z.Id : "UTC", Name = Describe(z, time.GetUtcNow()) })]);

    /// <summary>"(UTC+01:00) Europe/Madrid": the current offset (including daylight saving time) and the identifier.</summary>
    public static string Describe(TimeZoneInfo zone, DateTimeOffset now)
    {
        var offset = zone.GetUtcOffset(now);
        return $"(UTC{(offset < TimeSpan.Zero ? "-" : "+")}{offset:hh\\:mm}) {zone.Id}";
    }
}
