using DotFoundry.Metadata;

namespace DotFoundry.Runtime.Telemetry;

/// <summary>
/// What is running now, for the signals that do not know it themselves (an unexpected error, a lock, a long database
/// command): the extension whose code it is, a readable name of the operation and the host services of the request. The
/// runners open one around an action, a job, a subscriber or a report; the innermost one counts.
/// </summary>
public sealed class TelemetryContext : IDisposable
{
    private static readonly AsyncLocal<TelemetryContext?> Ambient = new();
    private readonly TelemetryContext? _previous;

    private TelemetryContext(ExtensionTelemetry hub, IServiceProvider host, MetadataModel? model, ExtensionMetadata? extension, string operation)
    {
        Hub = hub;
        Host = host;
        Model = model;
        Extension = extension;
        Operation = operation;
        _previous = Ambient.Value;
        Ambient.Value = this;
    }

    /// <summary>The innermost open context, or null.</summary>
    public static TelemetryContext? Current => Ambient.Value;

    public ExtensionTelemetry Hub { get; }
    public IServiceProvider Host { get; }
    public MetadataModel? Model { get; }

    /// <summary>The extension whose code runs; null for platform code.</summary>
    public ExtensionMetadata? Extension { get; }

    /// <summary>What runs, as people read it (<c>Customer Card · Post</c>, a job id).</summary>
    public string Operation { get; }

    /// <summary>
    /// Opens a context, or returns null if the host has no telemetry. Not <c>async</c>: it must become current in the caller.
    /// Close it with <c>using</c>.
    /// </summary>
    public static TelemetryContext? Enter(IServiceProvider? host, MetadataModel? model, ExtensionMetadata? extension, string operation)
        => host?.GetService(typeof(ExtensionTelemetry)) is ExtensionTelemetry hub ? new TelemetryContext(hub, host, model, extension, operation) : null;

    public void Dispose() => Ambient.Value = _previous;
}
