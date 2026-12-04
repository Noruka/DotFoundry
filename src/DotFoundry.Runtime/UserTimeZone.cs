using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime;

/// <summary>
/// The time zone that delimits days, weeks and months for the caller: the one chosen in *My settings*; otherwise the
/// browser's (set by the app root when the circuit opens); otherwise the environment's (for work without a browser:
/// jobs, API, emails); otherwise the platform's <c>DotFoundry:TimeZone</c>; otherwise UTC. Date-times are always
/// stored in UTC: the zone only decides where each period starts.
/// </summary>
public sealed class UserTimeZone(EnvironmentAccessor environment, PlatformOptions options)
{
    /// <summary>The zone the user chose in *My settings* (IANA identifier), or null.</summary>
    public string? Preferred { get; set; }

    /// <summary>The browser's zone (<c>Intl.DateTimeFormat().resolvedOptions().timeZone</c>), or null outside a circuit.</summary>
    public string? Browser { get; set; }

    /// <summary>The effective zone, following the order described on the class.</summary>
    public TimeZoneInfo Current => Find(Preferred) ?? Find(Browser) ?? Find(EnvironmentZone()) ?? Find(options.TimeZone) ?? TimeZoneInfo.Utc;

    private string? EnvironmentZone()
    {
        try { return environment.Current.TimeZone; }
        catch (InvalidOperationException) { return null; } // No environments loaded (tools, tests).
    }

    /// <summary>The zone with that identifier (IANA or Windows), or null if the system does not have it.</summary>
    public static TimeZoneInfo? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return TimeZoneInfo.TryFindSystemTimeZoneById(id.Trim(), out var zone) ? zone : null;
    }

    /// <summary>The zones offered for selection: the system ones, by offset and name.</summary>
    public static IReadOnlyList<TimeZoneInfo> All { get; } = [.. TimeZoneInfo.GetSystemTimeZones().Where(z => z.HasIanaId || z.Id == "UTC").OrderBy(z => z.BaseUtcOffset).ThenBy(z => z.Id, StringComparer.Ordinal)];
}
