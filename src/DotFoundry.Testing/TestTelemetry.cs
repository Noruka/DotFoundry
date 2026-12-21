using DotFoundry.Runtime.Telemetry;
using DotFoundry.Telemetry;

namespace DotFoundry.Testing;

/// <summary>
/// The telemetry events sent during a test: the extension's own (<see cref="ITelemetry{T}"/>) and the platform's signals
/// (ids starting with <c>DFT</c>). Nothing leaves the test.
/// </summary>
public sealed class TestTelemetry
{
    internal TelemetryRecorder Recorder { get; } = new();

    /// <summary>Every event sent since the start or the last <see cref="Clear"/>, oldest first.</summary>
    public IReadOnlyList<TestTelemetryEvent> Events => [.. Recorder.Events.Select(e => new TestTelemetryEvent(e.Id, e.Message, e.Severity, e.Extension?.Id,
        e.Dimensions ?? new Dictionary<string, string>()))];

    /// <summary>The events with that id.</summary>
    public IReadOnlyList<TestTelemetryEvent> WithId(string eventId) => [.. Events.Where(e => e.Id == eventId)];

    /// <summary>Forgets the events sent so far.</summary>
    public void Clear() => Recorder.Clear();
}

/// <summary>A telemetry event as a test sees it.</summary>
/// <param name="Id">The event id (<c>CRM-0001</c>, or a platform signal such as <c>DFT0006</c>).</param>
/// <param name="Message">The message.</param>
/// <param name="Severity">The severity.</param>
/// <param name="ExtensionId">The extension it is attributed to; null for the platform's own work.</param>
/// <param name="Dimensions">The dimensions the publisher would receive besides the common ones.</param>
public sealed record TestTelemetryEvent(string Id, string Message, TelemetrySeverity Severity, string? ExtensionId, IReadOnlyDictionary<string, string> Dimensions);

