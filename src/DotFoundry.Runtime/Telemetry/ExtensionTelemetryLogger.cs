using DotFoundry.Metadata;
using DotFoundry.Telemetry;

namespace DotFoundry.Runtime.Telemetry;

/// <summary>The telemetry and the model an environment's extension container hands to <see cref="ExtensionTelemetryLogger{T}"/>.</summary>
public sealed record TelemetryBinding(ExtensionTelemetry Hub, MetadataModel Model);

/// <summary><see cref="ITelemetry{T}"/>: the event is checked and sent as the extension that declares <typeparamref name="T"/>.</summary>
public sealed class ExtensionTelemetryLogger<T>(TelemetryBinding binding) : ITelemetry<T>
{
    public void LogEvent(string eventId, string message, IReadOnlyDictionary<string, string>? dimensions = null, TelemetrySeverity severity = TelemetrySeverity.Information)
    {
        ExtensionTelemetry.Validate(eventId, dimensions);
        binding.Hub.Emit(new TelemetryEvent(eventId, message ?? string.Empty, severity)
        {
            Extension = ExtensionTelemetry.ExtensionOf(binding.Model, typeof(T)),
            Dimensions = dimensions?.ToDictionary(d => d.Key, d => d.Value is { Length: > ExtensionTelemetry.MaxExtensionValue } value ? value[..ExtensionTelemetry.MaxExtensionValue] : d.Value ?? string.Empty),
        });
    }
}
