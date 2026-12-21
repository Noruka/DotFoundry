namespace DotFoundry.Runtime.Telemetry;

/// <summary>Thresholds of the platform's telemetry signals (<c>DotFoundry:Telemetry</c>).</summary>
public sealed class TelemetryOptions
{
    public const string Section = "DotFoundry:Telemetry";

    /// <summary>A page action that takes longer sends <see cref="TelemetrySignals.LongRunningAction"/> (10 s).</summary>
    public TimeSpan LongRunningAction { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>A database command that takes longer sends <see cref="TelemetrySignals.LongRunningQuery"/> (2 s).</summary>
    public TimeSpan LongRunningQuery { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>How many of the last events sent to each publisher the Admin center shows (50).</summary>
    public int RecentEvents { get; set; } = 50;
}
