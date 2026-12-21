using System.Collections.Concurrent;
using DotFoundry.Telemetry;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Resources;

namespace DotFoundry.Runtime.Telemetry;

/// <summary>Where the events for publishers go: by default an OpenTelemetry exporter per endpoint (<see cref="OtlpPublisherSink"/>).</summary>
public interface ITelemetryPublisherSink
{
    /// <summary>Sends one log record to <paramref name="endpoint"/> with <paramref name="headers"/>; it must not block or throw for long.</summary>
    void Send(Uri endpoint, IReadOnlyDictionary<string, string> headers, TelemetrySeverity severity, string eventId, string message,
        IReadOnlyList<KeyValuePair<string, object?>> attributes);
}

/// <summary>Sends nothing: for a container built without the host's telemetry.</summary>
public sealed class NullTelemetryPublisher : ITelemetryPublisherSink
{
    public static NullTelemetryPublisher Instance { get; } = new();

    public void Send(Uri endpoint, IReadOnlyDictionary<string, string> headers, TelemetrySeverity severity, string eventId, string message,
        IReadOnlyList<KeyValuePair<string, object?>> attributes)
    {
    }
}

/// <summary>
/// Sends publisher events with the OpenTelemetry protocol over HTTP: one logging pipeline per endpoint and headers, with its
/// own batch exporter that posts to <c>{endpoint}/v1/logs</c>. The connections go through the platform's outbound client,
/// which refuses private addresses. Singleton.
/// </summary>
public sealed class OtlpPublisherSink(IHttpClientFactory clients) : ITelemetryPublisherSink, IDisposable
{
    private readonly ConcurrentDictionary<string, Lazy<(ILoggerFactory Factory, ILogger Logger)>> _pipelines = new();

    public void Send(Uri endpoint, IReadOnlyDictionary<string, string> headers, TelemetrySeverity severity, string eventId, string message,
        IReadOnlyList<KeyValuePair<string, object?>> attributes)
    {
        var headerText = string.Join(",", headers.OrderBy(h => h.Key, StringComparer.Ordinal).Select(h => $"{h.Key}={h.Value}"));
        var pipeline = _pipelines.GetOrAdd(endpoint + "|" + headerText, _ => new Lazy<(ILoggerFactory, ILogger)>(() => Create(endpoint, headerText))).Value;
        var level = severity switch
        {
            TelemetrySeverity.Verbose => LogLevel.Debug,
            TelemetrySeverity.Warning => LogLevel.Warning,
            TelemetrySeverity.Error => LogLevel.Error,
            _ => LogLevel.Information,
        };
        pipeline.Logger.Log(level, new EventId(0, eventId), attributes, null, (_, _) => message);
    }

    private (ILoggerFactory, ILogger) Create(Uri endpoint, string headers)
    {
        var factory = LoggerFactory.Create(logging =>
        {
            logging.SetMinimumLevel(LogLevel.Trace);
            logging.AddOpenTelemetry(options =>
            {
                options.IncludeFormattedMessage = true;
                options.SetResourceBuilder(ResourceBuilder.CreateEmpty().AddService("dotfoundry"));
                options.AddOtlpExporter(exporter =>
                {
                    exporter.Protocol = OtlpExportProtocol.HttpProtobuf;
                    exporter.Endpoint = new Uri(endpoint, "v1/logs");
                    exporter.Headers = headers;
                    exporter.HttpClientFactory = () => clients.CreateClient(Http.OutboundOptions.HttpClientName);
                });
            });
        });
        return (factory, factory.CreateLogger(ExtensionTelemetry.Category));
    }

    public void Dispose()
    {
        foreach (var pipeline in _pipelines.Values.Where(p => p.IsValueCreated))
            pipeline.Value.Factory.Dispose();
    }
}
