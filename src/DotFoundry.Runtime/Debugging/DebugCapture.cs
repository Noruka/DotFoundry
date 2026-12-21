using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Debugging;

/// <summary>What a debug session records and its limits.</summary>
public sealed record DebugCaptureOptions(
    bool CaptureTableValues,
    bool CaptureSql,
    IReadOnlyCollection<(string File, int Line)> Points,
    int MaxEvents,
    long MaxBytes,
    int Depth,
    int Items,
    int TextLength)
{
    /// <summary>The tables whose row values may be recorded (and their subclasses); null: all. Other rows keep their keys only.</summary>
    public IReadOnlySet<Type>? ReadableTables { get; init; }

    /// <summary>Whether the values of a row of <paramref name="type"/> are recorded.</summary>
    public bool RecordsValuesOf(Type type)
    {
        if (!CaptureTableValues) return false;
        if (ReadableTables is null) return true;
        for (var current = type; current is not null && current != typeof(TableEntity); current = current.BaseType)
            if (ReadableTables.Contains(current)) return true;
        return false;
    }
}

/// <summary>
/// The recording of one debug session: lines hit (with their logical stack and variables), exceptions, SQL and the start
/// and end of each execution, as JSON lines in order. Thread-safe: an execution may run code in parallel. When it reaches
/// <see cref="DebugCaptureOptions.MaxEvents"/> or <see cref="DebugCaptureOptions.MaxBytes"/> it stops recording lines and
/// is marked <see cref="Truncated"/>.
/// </summary>
public sealed class DebugCapture(DebugCaptureOptions options, TimeProvider time)
{
    private readonly object _gate = new();
    private readonly List<string> _events = [];
    private readonly HashSet<int> _methods = [];
    private readonly DateTimeOffset _start = time.GetUtcNow();
    private long _bytes;
    private int _executions;
    private int _sequence;

    public DebugCaptureOptions Options => options;

    /// <summary>The debug session it records.</summary>
    public Guid SessionId { get; init; }

    public bool Truncated { get; private set; }

    /// <summary>The live debugger that stops the session's executions, if it is a live session.</summary>
    public LiveDebugger? Live { get; internal set; }

    /// <summary>The first error while recording (a value that could not be written); recording goes on.</summary>
    public string? Failure { get; private set; }

    public int Executions => _executions;

    public int Count
    {
        get { lock (_gate) return _events.Count; }
    }

    /// <summary>The events so far, in order.</summary>
    public IReadOnlyList<string> Events
    {
        get { lock (_gate) return [.. _events]; }
    }

    /// <summary>The ids of the instrumented methods that appear in the recording.</summary>
    public IReadOnlyList<int> Methods
    {
        get { lock (_gate) return [.. _methods]; }
    }

    /// <summary>Starts recording an execution.</summary>
    public DebugTrace Start(ExecutionOrigin? origin, string user, string? entry, Action? ended = null)
    {
        var trace = new DebugTrace(this, Interlocked.Increment(ref _executions), ended);
        Write(w =>
        {
            w.WriteString("kind", "start");
            w.WriteNumber("exec", trace.Execution);
            w.WriteString("origin", (origin?.Kind ?? ExecutionKind.System).ToString().ToLowerInvariant());
            w.WriteString("session", origin?.SessionId);
            w.WriteString("user", user);
            w.WriteString("entry", entry);
        }, line: false);
        Live?.Started(trace.Execution, entry);
        return trace;
    }

    /// <summary>Whether a line is recorded: all of them, or only the snappoints if the session has any.</summary>
    public bool Wants(ProbePoint point)
    {
        if (options.Points.Count == 0) return true;
        var file = Path.GetFileName(point.Document ?? string.Empty);
        return options.Points.Any(p => p.Line >= point.Line && p.Line <= Math.Max(point.Line, point.EndLine)
            && string.Equals(p.File, file, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Writes an event; a line is dropped once the limits are reached, an exception or an end still fit. Returns the
    /// event's JSON, recorded or not, for a live debugger; null if nothing was written.
    /// </summary>
    internal string? Write(Action<Utf8JsonWriter> write, bool line, int? method = null)
    {
        if (line && Truncated && Live is null) return null;
        var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("seq", Interlocked.Increment(ref _sequence));
            writer.WriteNumber("ms", (long)(time.GetUtcNow() - _start).TotalMilliseconds);
            write(writer);
            writer.WriteEndObject();
        }
        var json = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        lock (_gate)
        {
            if (line && (Truncated || _events.Count >= options.MaxEvents || _bytes + json.Length > options.MaxBytes))
            {
                Truncated = true;
                return json;
            }
            _events.Add(json);
            _bytes += json.Length;
            if (method is { } id) _methods.Add(id);
        }
        return json;
    }

    public void Fail(Exception exception) => Failure ??= $"{exception.GetType().Name}: {exception.Message}";
}

/// <summary>The recording of one execution (an action, a request, a job run) within a <see cref="DebugCapture"/>.</summary>
public sealed class DebugTrace(DebugCapture capture, int execution, Action? ended = null)
{
    public DebugCapture Capture { get; } = capture;

    public int Execution { get; } = execution;

    /// <summary>A line was reached: its stack of package frames and the values its probe passed.</summary>
    internal void Hit(int methodId, int pointIndex, object?[] values)
    {
        if (ProbeRegistry.Find(methodId) is not { } method || pointIndex >= method.Points.Count)
            return;
        var point = method.Points[pointIndex];
        if (!Capture.Wants(point))
            return;
        // Skips Hit and DebugProbe.Hit: the first package frame is the line itself.
        var frames = PackageFrames(new StackTrace(2, true));
        var depth = Math.Max(frames.Count, 1);
        var json = Capture.Write(w =>
        {
            w.WriteString("kind", "hit");
            w.WriteNumber("exec", Execution);
            w.WriteNumber("method", methodId);
            w.WriteNumber("point", pointIndex);
            w.WriteNumber("line", point.Line);
            w.WriteString("file", point.Document);
            w.WriteNumber("depth", depth);
            WriteFrames(w, frames);
            w.WriteStartArray("values");
            var writer = new DebugValueWriter(Capture.Options);
            for (var i = 0; i < values.Length && i < point.Names.Count; i++)
                writer.Write(w, point.Names[i], values[i], 0);
            w.WriteEndArray();
        }, line: true, method: methodId);
        Capture.Live?.OnHit(Execution, point, depth, json);
    }

    /// <summary>An exception was thrown in or through package code (first chance: before any handler runs).</summary>
    internal void Thrown(Exception exception)
    {
        var frames = PackageFrames(new StackTrace(3, true));
        if (frames.Count == 0)
            return;
        var json = Capture.Write(w =>
        {
            w.WriteString("kind", "exception");
            w.WriteNumber("exec", Execution);
            w.WriteString("type", exception.GetType().FullName);
            w.WriteString("message", Truncate(exception.Message, Capture.Options.TextLength));
            WriteFrames(w, frames);
        }, line: false);
        Capture.Live?.OnThrown(Execution, frames.Count, json);
    }

    /// <summary>A command sent to the database; parameter values are masked.</summary>
    public void Sql(string command, IEnumerable<string> parameters, double milliseconds)
    {
        if (!Capture.Options.CaptureSql) return;
        Capture.Write(w =>
        {
            w.WriteString("kind", "sql");
            w.WriteNumber("exec", Execution);
            w.WriteString("command", Truncate(command, Capture.Options.TextLength * 4));
            w.WriteStartArray("parameters");
            foreach (var parameter in parameters)
                w.WriteStringValue(parameter + " = ***");
            w.WriteEndArray();
            w.WriteNumber("duration", Math.Round(milliseconds, 2));
        }, line: true);
    }

    /// <summary>The execution finished.</summary>
    public void End()
    {
        Capture.Write(w =>
        {
            w.WriteString("kind", "end");
            w.WriteNumber("exec", Execution);
        }, line: false);
        Capture.Live?.Ended(Execution);
        ended?.Invoke();
    }

    private static List<(string Type, string Method, string? File, int Line)> PackageFrames(StackTrace trace)
    {
        var frames = new List<(string, string, string?, int)>();
        foreach (var frame in trace.GetFrames())
        {
            if (!ProbeNames.IsPackageFrame(frame) || frame.GetMethod() is not { } method)
                continue;
            var (type, name) = ProbeNames.Of(method);
            frames.Add((type, name, frame.GetFileName(), frame.GetFileLineNumber()));
        }
        return frames;
    }

    private static void WriteFrames(Utf8JsonWriter w, List<(string Type, string Method, string? File, int Line)> frames)
    {
        w.WriteStartArray("frames");
        foreach (var (type, method, file, line) in frames)
        {
            w.WriteStartObject();
            w.WriteString("type", type);
            w.WriteString("method", method);
            w.WriteString("file", file);
            w.WriteNumber("line", line);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    internal static string Truncate(string text, int length) => text.Length <= length ? text : text[..length] + "…";
}

/// <summary>
/// Writes a captured value as <c>{"n": name, "t": type, "v": text, "c": [children]}</c>, within the session's limits
/// (depth, items per collection, text length). Secrets (<see cref="SecretAttribute"/>, and names such as password or token)
/// are written as <c>***</c>. Only package objects, table rows, collections and compiler-generated objects are expanded;
/// a platform service shows only its type, so reading a value never runs platform code.
/// </summary>
public sealed class DebugValueWriter(DebugCaptureOptions options)
{
    private static readonly string[] SecretNames = ["password", "secret", "token", "apikey", "api_key", "credential", "connectionstring"];

    public void Write(Utf8JsonWriter w, string name, object? value, int depth)
    {
        w.WriteStartObject();
        w.WriteString("n", name);
        if (value is null)
        {
            w.WriteString("v", "null");
            w.WriteEndObject();
            return;
        }
        var type = value.GetType();
        w.WriteString("t", TypeName(type));
        if (IsSecret(name))
            w.WriteString("v", "***");
        else if (Simple(value) is { } text)
            w.WriteString("v", DebugTrace.Truncate(text, options.TextLength));
        else if (value is byte[] bytes)
            w.WriteString("v", $"byte[{bytes.Length}]");
        else if (depth >= options.Depth)
            w.WriteString("v", Summary(value));
        else if (value is IDictionary dictionary)
            Children(w, Summary(value), dictionary.Keys.Cast<object?>().Take(options.Items).Select(k => ($"[{Simple(k) ?? TypeName(k?.GetType())}]", Safe(() => dictionary[k!]))), depth);
        else if (value is IEnumerable sequence && Expandable(type))
            Children(w, Summary(value), sequence.Cast<object?>().Take(options.Items).Select((item, i) => ($"[{i}]", item)), depth);
        else if (value is TableEntity row)
            Children(w, Summary(value), Members(row, keysOnly: !options.RecordsValuesOf(type)), depth);
        else if (Expandable(type))
            Children(w, Summary(value), Members(value, keysOnly: false), depth);
        else
            w.WriteString("v", Summary(value));
        w.WriteEndObject();
    }

    private void Children(Utf8JsonWriter w, string summary, IEnumerable<(string Name, object? Value)> children, int depth)
    {
        w.WriteString("v", summary);
        w.WriteStartArray("c");
        foreach (var (name, value) in children)
            Write(w, name, value, depth + 1);
        w.WriteEndArray();
    }

    /// <summary>
    /// The members shown for an object: public properties and fields; for compiler-generated classes (closures, state
    /// machines), the fields with their source names; for a table row without values, only its keys.
    /// </summary>
    private static IEnumerable<(string, object?)> Members(object value, bool keysOnly)
    {
        var type = value.GetType();
        if (keysOnly)
        {
            yield return ("SystemId", ((TableEntity)value).SystemId);
            foreach (var key in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.IsDefined(typeof(KeyAttribute), true)))
                yield return (key.Name, Safe(() => key.GetValue(value)));
            yield break;
        }
        if (type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false))
        {
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                if (ProbeNames.FieldName(field.Name) is { } name)
                    yield return (name, Safe(() => field.GetValue(value)));
            yield break;
        }
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || property.GetMethod is null)
                continue;
            yield return (property.Name, property.IsDefined(typeof(SecretAttribute), true) ? "***" : Safe(() => property.GetValue(value)));
        }
        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            yield return (field.Name, Safe(() => field.GetValue(value)));
    }

    /// <summary>Package types, table rows, anonymous and generated types, arrays and BCL collections.</summary>
    private static bool Expandable(Type type)
    {
        if (type.IsArray || ExtensionExecution.IsPackageCode(type) || typeof(TableEntity).IsAssignableFrom(type)
            || type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false))
            return true;
        var assembly = type.Assembly.GetName().Name ?? string.Empty;
        return (assembly == "System.Private.CoreLib" || assembly.StartsWith("System.Collections", StringComparison.Ordinal))
            && (typeof(IEnumerable).IsAssignableFrom(type) || type.IsGenericType && type.Name.StartsWith("ValueTuple", StringComparison.Ordinal) || type.Name.StartsWith("KeyValuePair", StringComparison.Ordinal));
    }

    private static string? Simple(object? value) => value switch
    {
        null => null,
        string text => text,
        char c => c.ToString(),
        bool b => b ? "true" : "false",
        Enum e => e.ToString(),
        DateTime d => d.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset d => d.ToString("O", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("O", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("O", CultureInfo.InvariantCulture),
        Guid or TimeSpan => value.ToString(),
        IFormattable f when value.GetType().IsPrimitive || value is decimal => f.ToString(null, CultureInfo.InvariantCulture),
        _ => null,
    };

    private string Summary(object value) => value switch
    {
        ICollection collection => $"{TypeName(value.GetType())} (Count = {collection.Count})",
        TableEntity row => $"{TypeName(value.GetType())} {row.SystemId}",
        _ => TypeName(value.GetType()),
    };

    private static object? Safe(Func<object?> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return $"<{(ex is TargetInvocationException { InnerException: { } inner } ? inner : ex).GetType().Name}>";
        }
    }

    private static bool IsSecret(string name)
    {
        var lower = name.ToLowerInvariant();
        return SecretNames.Any(lower.Contains);
    }

    public static string TypeName(Type? type)
    {
        if (type is null) return "null";
        if (type.IsArray) return TypeName(type.GetElementType()) + "[]";
        if (Nullable.GetUnderlyingType(type) is { } underlying) return TypeName(underlying) + "?";
        if (!type.IsGenericType) return type.Name;
        var name = type.Name;
        var tick = name.IndexOf('`');
        return $"{(tick > 0 ? name[..tick] : name)}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>";
    }
}
