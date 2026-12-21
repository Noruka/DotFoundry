namespace DotFoundry.Telemetry;

/// <summary>
/// Sends the extension's own telemetry events. Request it like <c>ILogger&lt;T&gt;</c>, with any class of the extension as
/// <typeparamref name="T"/> (usually the class that logs): the event is attributed to the extension that declares
/// <typeparamref name="T"/>.
/// <para>
/// Every event goes to the instance's OpenTelemetry endpoint, if the instance has one. If the extension declares its own
/// endpoint (<see cref="Extensions.ExtensionAttribute.Telemetry"/>) and platform staff allowed sending to it, the event also
/// goes there, as an OpenTelemetry log record with the dimensions as attributes.
/// </para>
/// <para>
/// Never put field values or personal data in the message or the dimensions: the user and the company are added by the
/// platform, as hashes for the publisher.
/// </para>
/// </summary>
/// <typeparam name="T">A class of the extension that sends the events.</typeparam>
public interface ITelemetry<T>
{
    /// <summary>
    /// Sends an event. <paramref name="eventId"/> identifies the kind of event (<c>CRM-0001</c>): letters, digits, <c>-</c>,
    /// <c>_</c> and <c>.</c>, up to 64 characters, not starting with <c>DFT</c>, which the platform's own signals use
    /// (<c>DF0611</c>). Up to 30 dimensions, with names made of letters, digits, <c>_</c> and <c>.</c> (<c>DF0612</c>);
    /// longer values are cut at 1,000 characters.
    /// </summary>
    /// <param name="eventId">The event's fixed id, the same every time this kind of event is sent.</param>
    /// <param name="message">A short text that says what happened, without data values.</param>
    /// <param name="dimensions">Extra values to filter and group by (<c>{"documentType", "Invoice"}</c>).</param>
    /// <param name="severity">How important the event is.</param>
    void LogEvent(string eventId, string message, IReadOnlyDictionary<string, string>? dimensions = null, TelemetrySeverity severity = TelemetrySeverity.Information);
}

/// <summary>How important a telemetry event is; it becomes the log record's severity.</summary>
public enum TelemetrySeverity
{
    /// <summary>Detail for diagnosing a problem.</summary>
    Verbose,

    /// <summary>Something that happened as expected.</summary>
    Information,

    /// <summary>Something unusual that did not stop the work.</summary>
    Warning,

    /// <summary>Something that failed.</summary>
    Error,
}
