using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using DotFoundry.ControlPlane;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Telemetry;
using Microsoft.Extensions.Logging;

namespace DotFoundry.Runtime.Telemetry;

/// <summary>A telemetry event: an extension's own (<see cref="ITelemetry{T}"/>) or a platform signal (<see cref="TelemetrySignals"/>).</summary>
public sealed record TelemetryEvent(string Id, string Message, TelemetrySeverity Severity = TelemetrySeverity.Information)
{
    /// <summary>The extension it is about; null for the platform's own work (then only the instance receives it).</summary>
    public ExtensionMetadata? Extension { get; init; }

    /// <summary>Values both the instance and the publisher receive.</summary>
    public IReadOnlyDictionary<string, string>? Dimensions { get; init; }

    /// <summary>Values only the instance receives: texts that may carry data, such as an error message.</summary>
    public IReadOnlyDictionary<string, string>? InstanceOnly { get; init; }

    /// <summary>Where it happened, when it is not the current execution (a job entry, an install).</summary>
    public TelemetryOrigin? Origin { get; init; }
}

/// <summary>The environment, company and user an event comes from.</summary>
public sealed record TelemetryOrigin(string? Environment, EnvironmentType? EnvironmentType, string? Company, string? User)
{
    public static TelemetryOrigin None { get; } = new(null, null, null, null);
}

/// <summary>Keeps every event sent, in order (the test kit's <c>TestTelemetry</c>).</summary>
public sealed class TelemetryRecorder
{
    private readonly ConcurrentQueue<TelemetryEvent> _events = new();

    public IReadOnlyList<TelemetryEvent> Events => [.. _events];

    public void Add(TelemetryEvent e) => _events.Enqueue(e);

    public void Clear() => _events.Clear();
}

/// <summary>An event as it was sent to a publisher, for the Admin center.</summary>
public sealed record SentTelemetryEvent(DateTimeOffset At, string EventId, TelemetrySeverity Severity, string Message, string Attributes);

/// <summary>
/// Sends telemetry events. Every event becomes a log record of the <see cref="Category"/> category, which the host's
/// OpenTelemetry pipeline exports to the instance's endpoint (<c>OTEL_EXPORTER_OTLP_ENDPOINT</c>). An event about an
/// extension that declares a publisher endpoint also goes there, if platform staff allowed it
/// (<see cref="ExtensionTelemetrySettings"/>): with the user, the company and the environment as keyed hashes and without
/// the instance-only values. Sending never fails the work that sends. Singleton.
/// </summary>
public sealed partial class ExtensionTelemetry
{
    /// <summary>The log category of the events.</summary>
    public const string Category = "DotFoundry.Telemetry";

    private const int MaxDimensions = 30;
    private const int MaxValue = 4000;

    /// <summary>The longest dimension value an extension can send; longer ones are cut.</summary>
    public const int MaxExtensionValue = 1000;
    private const int MaxMessage = 2000;

    private readonly TelemetryOptions _options;
    private readonly ILogger _instance;
    private readonly ILogger _logger;
    private readonly ExtensionTelemetrySettings? _settings;
    private readonly ITelemetryPublisherSink _publisher;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<(string Extension, string Endpoint), ConcurrentQueue<SentTelemetryEvent>> _recent = new();
    private readonly ConcurrentDictionary<(string Extension, string Endpoint), bool> _waiting = new();
    private static readonly string PlatformVersion = typeof(ExtensionTelemetry).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    private readonly TelemetryRecorder? _recorder;

    public ExtensionTelemetry(TelemetryOptions options, ILoggerFactory loggers, ITelemetryPublisherSink publisher, TimeProvider time, ExtensionTelemetrySettings? settings = null,
        TelemetryRecorder? recorder = null)
    {
        _recorder = recorder;
        _options = options;
        _instance = loggers.CreateLogger(Category);
        _logger = loggers.CreateLogger<ExtensionTelemetry>();
        _settings = settings;
        _publisher = publisher;
        _time = time;
    }

    public TelemetryOptions Options => _options;

    /// <summary>Sends the event to the instance and, if allowed, to the extension's publisher.</summary>
    public void Emit(TelemetryEvent e)
    {
        // Sending can run database commands of its own (reading the settings); their signals are not sent.
        if (_emitting) return;
        _emitting = true;
        try
        {
            var origin = e.Origin ?? CurrentOrigin();
            var message = Cut(e.Message, MaxMessage);
            var shared = Shared(e, origin);
            var instance = new List<KeyValuePair<string, object?>>(shared)
            {
                new("dotfoundry.environment", origin.Environment),
                new("dotfoundry.company", origin.Company),
                new("dotfoundry.user", origin.User),
            };
            foreach (var (key, value) in e.InstanceOnly ?? Empty)
                instance.Add(new(key, Cut(value, MaxValue)));
            _instance.Log(Level(e.Severity), new EventId(0, e.Id), new TelemetryState(message, instance), null, static (state, _) => state.Message);
            _recorder?.Add(e with { Message = message, Origin = origin });

            if (e.Extension is not { Telemetry: { } endpoint } extension) return;
            var setting = _settings?.Allowed(extension.Id, endpoint);
            if (setting is null)
            {
                if (_waiting.TryAdd((extension.Id, endpoint.ToString()), true))
                    _logger.LogInformation("{Extension} declares the telemetry endpoint {Endpoint}; nothing is sent there until platform staff allow it in the Admin center. ({Code})",
                        extension.Id, endpoint, TelemetryErrors.PublisherNotAllowed);
                return;
            }
            var hashKey = setting.HashKey.ToByteArray();
            var publisher = new List<KeyValuePair<string, object?>>(shared)
            {
                new("dotfoundry.environment", Hash(hashKey, origin.Environment)),
                new("dotfoundry.company", Hash(hashKey, origin.Company)),
                new("dotfoundry.user", Hash(hashKey, origin.User)),
            };
            _publisher.Send(endpoint, extension.TelemetryHeaders, e.Severity, e.Id, message, publisher);
            Remember(extension.Id, endpoint.ToString(), new SentTelemetryEvent(_time.GetUtcNow(), e.Id, e.Severity, message,
                string.Join("; ", publisher.Where(a => a.Value is not null).Select(a => $"{a.Key}={a.Value}"))));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Telemetry event {Event} could not be sent.", e.Id);
        }
        finally
        {
            _emitting = false;
        }
    }

    [ThreadStatic]
    private static bool _emitting;

    /// <summary>The last events sent to that publisher endpoint by this process, newest first.</summary>
    public IReadOnlyList<SentTelemetryEvent> Recent(string extensionId, string endpoint)
        => _recent.TryGetValue((extensionId, endpoint), out var queue) ? [.. queue.Reverse()] : [];

    /// <summary>
    /// Checks an extension's event (<see cref="ITelemetry{T}.LogEvent"/>): the id (<c>DF0611</c>) and the dimensions
    /// (<c>DF0612</c>). Throws <see cref="ArgumentException"/>.
    /// </summary>
    public static void Validate(string eventId, IReadOnlyDictionary<string, string>? dimensions)
    {
        if (string.IsNullOrWhiteSpace(eventId) || eventId.Length > 64 || !eventId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
            || eventId.StartsWith(TelemetrySignals.Prefix, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"'{eventId}' is not a valid telemetry event id: use up to 64 letters, digits, '-', '_' or '.', not starting with '{TelemetrySignals.Prefix}'. ({TelemetryErrors.InvalidEventId})", nameof(eventId));
        if (dimensions is null) return;
        if (dimensions.Count > MaxDimensions)
            throw new ArgumentException($"A telemetry event has at most {MaxDimensions} dimensions; this one has {dimensions.Count}. ({TelemetryErrors.InvalidDimension})", nameof(dimensions));
        foreach (var name in dimensions.Keys)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 64 || !char.IsAsciiLetter(name[0]) || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.')
                || name.StartsWith("dotfoundry.", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"'{name}' is not a valid telemetry dimension name: start with a letter, then letters, digits, '_' or '.', up to 64, not starting with 'dotfoundry.'. ({TelemetryErrors.InvalidDimension})", nameof(dimensions));
        }
    }

    /// <summary>The extension that declares <paramref name="type"/> in the model, or null for platform code.</summary>
    public static ExtensionMetadata? ExtensionOf(MetadataModel? model, Type? type)
    {
        if (model is null || type is null) return null;
        foreach (var extension in model.Extensions)
            if (extension.Assembly == type.Assembly) return extension;
        return null;
    }

    /// <summary>
    /// The extension whose code threw <paramref name="exception"/> (the innermost frame of an extension) and that extension's
    /// stack lines only; without extension frames, <paramref name="fallback"/> and no lines.
    /// </summary>
    public static (ExtensionMetadata? Extension, string Stack) ExtensionFrames(MetadataModel? model, Exception exception, ExtensionMetadata? fallback = null)
    {
        if (model is null) return (fallback, string.Empty);
        var chain = new List<Exception>();
        for (var current = exception; current is not null; current = current.InnerException) chain.Add(current);
        ExtensionMetadata? owner = null;
        var lines = new List<string>();
        foreach (var current in Enumerable.Reverse(chain))
        {
            foreach (var frame in new StackTrace(current, false).GetFrames())
            {
                var method = frame.GetMethod();
                var type = method?.DeclaringType;
                if (method is null || type is null || ExtensionOf(model, type) is not { } extension) continue;
                owner ??= extension;
                if (extension != owner || lines.Count >= 20) continue;
                lines.Add("at " + Describe(type, method.Name));
            }
        }
        return (owner ?? fallback, string.Join("\n", lines.Distinct()));
    }

    /// <summary>The platform error codes (<c>DF0381</c>) a message mentions, separated by commas: they say what failed without its data.</summary>
    public static string CodesIn(string? message)
        => message is null ? string.Empty : string.Join(",", ErrorCode().Matches(message).Select(m => m.Value).Distinct());

    [System.Text.RegularExpressions.GeneratedRegex(@"\bDF\d{4}\b")]
    private static partial System.Text.RegularExpressions.Regex ErrorCode();

    private static string Describe(Type type, string method)
    {
        // An async method runs in a generated state machine: <Name>d__N.MoveNext, nested in the real class.
        if (type.Name.StartsWith('<') && type.Name.IndexOf('>') is var end and > 1 && type.DeclaringType is { } owner)
            return $"{owner.FullName}.{type.Name[1..end]}";
        return $"{type.FullName}.{method}";
    }

    private static List<KeyValuePair<string, object?>> Shared(TelemetryEvent e, TelemetryOrigin origin)
    {
        var attributes = new List<KeyValuePair<string, object?>>
        {
            new("dotfoundry.event_id", e.Id),
            new("dotfoundry.version", PlatformVersion),
        };
        if (e.Extension is { } extension)
        {
            attributes.Add(new("dotfoundry.extension.id", extension.Id));
            attributes.Add(new("dotfoundry.extension.name", extension.Name));
            attributes.Add(new("dotfoundry.extension.version", ExtensionVersion.Format(extension.Version)));
        }
        if (origin.EnvironmentType is { } type)
            attributes.Add(new("dotfoundry.environment.type", type.ToString()));
        foreach (var (key, value) in e.Dimensions ?? Empty)
            attributes.Add(new(key, Cut(value, MaxValue)));
        return attributes;
    }

    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();

    /// <summary>Where the current code runs: the telemetry context's host or the current execution's.</summary>
    public static TelemetryOrigin CurrentOrigin()
    {
        var host = TelemetryContext.Current?.Host ?? ExtensionExecution.Current?.Host;
        if (host is null) return TelemetryOrigin.None;
        var accessor = host.GetService(typeof(EnvironmentAccessor)) as EnvironmentAccessor;
        var environment = accessor?.HasSelection == true ? accessor.Current : null;
        return new TelemetryOrigin(environment?.Name, environment?.Type, accessor?.CompanyName, UserOf(host.GetService(typeof(ICurrentUser)) as ICurrentUser));
    }

    /// <summary>How an event names the user: the user code, else the id of an API client, else <c>SYSTEM</c>.</summary>
    public static string? UserOf(ICurrentUser? user) => user is null ? null
        : user.UserCode ?? (user.UserId != Guid.Empty ? user.UserId.ToString() : "SYSTEM");

    private static string? Hash(byte[] key, string? value)
        => string.IsNullOrEmpty(value) ? null : Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(value)))[..16].ToLowerInvariant();

    private static string Cut(string? value, int max) => value is null ? string.Empty : value.Length <= max ? value : value[..max];

    private void Remember(string extension, string endpoint, SentTelemetryEvent sent)
    {
        var queue = _recent.GetOrAdd((extension, endpoint), _ => new ConcurrentQueue<SentTelemetryEvent>());
        queue.Enqueue(sent);
        while (queue.Count > Math.Max(1, _options.RecentEvents) && queue.TryDequeue(out _)) { }
    }

    private static LogLevel Level(TelemetrySeverity severity) => severity switch
    {
        TelemetrySeverity.Verbose => LogLevel.Debug,
        TelemetrySeverity.Warning => LogLevel.Warning,
        TelemetrySeverity.Error => LogLevel.Error,
        _ => LogLevel.Information,
    };

    /// <summary>The log state: OpenTelemetry exports its pairs as the record's attributes.</summary>
    private sealed class TelemetryState(string message, List<KeyValuePair<string, object?>> attributes) : IReadOnlyList<KeyValuePair<string, object?>>
    {
        public string Message => message;
        public int Count => attributes.Count;
        public KeyValuePair<string, object?> this[int index] => attributes[index];
        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => attributes.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        public override string ToString() => message;
    }
}
