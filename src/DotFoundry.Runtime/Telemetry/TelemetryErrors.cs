namespace DotFoundry.Runtime.Telemetry;

/// <summary>
/// Codes of extension telemetry (range <c>DF0610</c>–<c>DF0619</c>). <c>DF0610</c> is the compiler's
/// (<c>MetadataErrorCodes.InvalidTelemetryEndpoint</c>).
/// </summary>
public static class TelemetryErrors
{
    /// <summary>An event id that is empty, too long, has other characters or starts with the platform's <c>DFT</c>.</summary>
    public const string InvalidEventId = "DF0611";

    /// <summary>More than 30 dimensions, or a dimension name that is not valid or starts with <c>dotfoundry.</c>.</summary>
    public const string InvalidDimension = "DF0612";

    /// <summary>Logged once per process: an extension declares a publisher endpoint that platform staff have not allowed (yet).</summary>
    public const string PublisherNotAllowed = "DF0613";
}
