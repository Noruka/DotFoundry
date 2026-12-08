using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DotFoundry.Cli.Debugging;

/// <summary>
/// A Debug Adapter Protocol server for VS Code. <c>launch</c> replays a <see cref="Snapshot"/>: each recorded execution is
/// a thread, each recorded line a stop with its stack and variables. Continue goes to the next breakpoint or exception;
/// step over, into and out follow the recorded call depth; step back and reverse continue walk the recording backwards.
/// <c>attach</c> connects to a live sandbox debug session instead (<see cref="LiveConnection"/>): the environment stops the
/// session's executions at the breakpoints and this adapter shows each stop. Either way nothing is evaluated: only
/// recorded variables can be read (decision D8).
/// </summary>
public sealed partial class ReplayAdapter(Stream input, Stream output, TextWriter? log = null)
{
    private readonly SemaphoreSlim _state = new(1, 1);
    private Snapshot? _snapshot;
    private string? _sourceRoot;
    private int _position = -1;
    private int _sequence;
    private readonly Dictionary<string, HashSet<int>> _breakpoints = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, JsonElement> _handles = [];
    private readonly Dictionary<string, string?> _sources = new(StringComparer.Ordinal);
    private bool _stopOnEntry = true;
    private bool _exceptions = true;

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        while (!cancellationToken.IsCancellationRequested && await ReadAsync(cancellationToken) is { } message)
        {
            if (message["type"]?.GetValue<string>() != "request")
                continue;
            var command = message["command"]?.GetValue<string>() ?? string.Empty;
            var arguments = message["arguments"] as JsonObject ?? [];
            await _state.WaitAsync(cancellationToken);
            try
            {
                if (!await (_live is null ? HandleAsync(message, command, arguments) : HandleLiveAsync(message, command, arguments)))
                    return;
            }
            catch (Exception ex) when (ex is CliException or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or System.Net.WebSockets.WebSocketException)
            {
                await RespondAsync(message, success: false, message: ex.Message);
            }
            finally
            {
                _state.Release();
            }
        }
        if (_live is not null)
            await _live.DisposeAsync();
    }

    private async Task<bool> HandleAsync(JsonNode request, string command, JsonObject arguments)
    {
        switch (command)
        {
            case "initialize":
                await RespondAsync(request, new JsonObject
                {
                    ["supportsConfigurationDoneRequest"] = true,
                    ["supportsStepBack"] = true,
                    ["supportsEvaluateForHovers"] = true,
                    ["supportsTerminateRequest"] = true,
                    ["exceptionBreakpointFilters"] = new JsonArray(new JsonObject
                    {
                        ["filter"] = "all",
                        ["label"] = Texts.T("Exceptions in extension code"),
                        ["default"] = true,
                    }),
                });
                await EventAsync("initialized");
                return true;
            case "launch":
                var path = arguments["snapshot"]?.GetValue<string>() ?? throw new CliException(CliErrors.DebugFailed, Texts.T("Say which .dfsnap file to replay (\"snapshot\" in launch.json)."));
                _snapshot = Snapshot.Read(path);
                _sourceRoot = arguments["sourceRoot"]?.GetValue<string>();
                _stopOnEntry = arguments["stopOnEntry"]?.GetValue<bool>() ?? true;
                await RespondAsync(request);
                await OutputAsync(Texts.T("Replaying {0}: {1} execution(s), {2} event(s) from {3}.", Path.GetFileName(path), _snapshot.Executions, _snapshot.Events.Count, _snapshot.Environment));
                if (_snapshot.Truncated)
                    await OutputAsync(Texts.T("The recording was truncated: it reached its limit of events before the session closed."));
                return true;
            case "attach":
                await AttachAsync(request, arguments);
                return true;
            case "setExceptionBreakpoints":
                _exceptions = (arguments["filters"] as JsonArray ?? []).Any(f => f?.GetValue<string>() == "all");
                await RespondAsync(request);
                return true;
            case "setBreakpoints":
                var source = arguments["source"]?["path"]?.GetValue<string>() ?? string.Empty;
                var lines = (arguments["breakpoints"] as JsonArray ?? []).Select(b => b?["line"]?.GetValue<int>() ?? 0).Where(l => l > 0).ToList();
                _breakpoints[Path.GetFileName(source)] = [.. lines];
                await RespondAsync(request, new JsonObject { ["breakpoints"] = new JsonArray([.. lines.Select(l => (JsonNode)new JsonObject { ["verified"] = true, ["line"] = l })]) });
                return true;
            case "configurationDone":
                await RespondAsync(request);
                if (_stopOnEntry) await MoveAsync(Next(-1, _ => true), "entry");
                else await MoveAsync(Next(-1, IsStop), "breakpoint");
                return true;
            case "threads":
                await RespondAsync(request, new JsonObject { ["threads"] = Threads() });
                return true;
            case "stackTrace":
                await RespondAsync(request, StackTrace(arguments["threadId"]?.GetValue<int>() ?? 0));
                return true;
            case "scopes":
                await RespondAsync(request, new JsonObject { ["scopes"] = Scopes(arguments["frameId"]?.GetValue<int>() ?? 0) });
                return true;
            case "variables":
                await RespondAsync(request, new JsonObject { ["variables"] = Variables(arguments["variablesReference"]?.GetValue<int>() ?? 0) });
                return true;
            case "evaluate":
                var found = Evaluate(arguments["expression"]?.GetValue<string>() ?? string.Empty, Frame(arguments) ?? Current);
                if (found is null)
                    await RespondAsync(request, success: false, message: Texts.T("Only recorded variables can be read."));
                else
                    await RespondAsync(request, Variable(found.Value, "result"));
                return true;
            case "continue":
                await RespondAsync(request, new JsonObject { ["allThreadsContinued"] = true });
                await MoveAsync(Next(_position, IsStop), "breakpoint");
                return true;
            case "reverseContinue":
                await RespondAsync(request);
                await MoveAsync(Previous(_position, IsStop) ?? Next(-1, _ => true), "breakpoint");
                return true;
            case "next":
                await RespondAsync(request);
                await MoveAsync(Step(e => Depth(e) <= Depth(Current)), "step");
                return true;
            case "stepIn":
                await RespondAsync(request);
                await MoveAsync(Step(_ => true), "step");
                return true;
            case "stepOut":
                await RespondAsync(request);
                await MoveAsync(Step(e => Depth(e) < Depth(Current)), "step");
                return true;
            case "stepBack":
                await RespondAsync(request);
                var execution = Snapshot.Execution(Current);
                await MoveAsync(Previous(_position, e => Snapshot.Execution(e) == execution && IsLine(e)) ?? _position, "step");
                return true;
            case "pause":
                await RespondAsync(request);
                await EventAsync("stopped", new JsonObject { ["reason"] = "pause", ["threadId"] = Snapshot.Execution(Current), ["allThreadsStopped"] = true });
                return true;
            case "disconnect":
            case "terminate":
                await RespondAsync(request);
                if (command == "terminate") await EventAsync("terminated");
                return command != "disconnect";
            default:
                await RespondAsync(request, success: false, message: $"'{command}' is not supported by the snapshot replay.");
                return true;
        }
    }

    private JsonElement Current => _position >= 0 && _position < Events.Count ? Events[_position] : default;

    private IReadOnlyList<JsonElement> Events => _snapshot?.Events ?? _liveEvents;

    /// <summary>The event of the stack frame a request names (<c>frameId</c>).</summary>
    private JsonElement? Frame(JsonObject arguments)
        => arguments["frameId"]?.GetValue<int>() is { } frame && frame / 100 < Events.Count && frame >= 0 ? Events[frame / 100] : null;

    private static bool IsLine(JsonElement e) => Snapshot.Kind(e) is "hit" or "exception";

    private static int Depth(JsonElement e) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("depth", out var depth) ? depth.GetInt32() : 0;

    /// <summary>A breakpoint's line or an exception.</summary>
    private bool IsStop(JsonElement e)
    {
        if (Snapshot.Kind(e) == "exception") return _exceptions;
        return Snapshot.Kind(e) == "hit" && Snapshot.Text(e, "file") is { } file && e.TryGetProperty("line", out var line)
            && _breakpoints.TryGetValue(Path.GetFileName(file), out var lines) && lines.Contains(line.GetInt32());
    }

    private int? Next(int from, Func<JsonElement, bool> stop)
    {
        for (var i = from + 1; i < Events.Count; i++)
            if (IsLine(Events[i]) && stop(Events[i])) return i;
        return null;
    }

    private int? Previous(int from, Func<JsonElement, bool> stop)
    {
        for (var i = from - 1; i >= 0; i--)
            if (IsLine(Events[i]) && stop(Events[i])) return i;
        return null;
    }

    /// <summary>The next line of the same execution that passes <paramref name="fits"/>, or the end of the recording.</summary>
    private int? Step(Func<JsonElement, bool> fits)
    {
        var execution = Snapshot.Execution(Current);
        return Next(_position, e => Snapshot.Execution(e) == execution && fits(e));
    }

    private async Task MoveAsync(int? target, string reason)
    {
        if (target is not { } position)
        {
            await EventAsync("terminated");
            return;
        }
        // SQL commands between the two stops are shown in the debug console.
        for (var i = Math.Max(_position + 1, 0); i < position; i++)
            if (Snapshot.Kind(Events[i]) == "sql")
                await OutputAsync($"SQL ({Events[i].GetProperty("duration").GetDouble()} ms): {Snapshot.Text(Events[i], "command")}");
        _position = position;
        _handles.Clear();
        var current = Current;
        var body = new JsonObject { ["reason"] = Snapshot.Kind(current) == "exception" ? "exception" : reason, ["threadId"] = Snapshot.Execution(current), ["allThreadsStopped"] = true };
        if (Snapshot.Kind(current) == "exception")
            body["text"] = $"{Snapshot.Text(current, "type")}: {Snapshot.Text(current, "message")}";
        await EventAsync("stopped", body);
    }

    private JsonArray Threads()
    {
        var threads = new JsonArray();
        foreach (var start in Events.Where(e => Snapshot.Kind(e) == "start"))
        {
            var id = Snapshot.Execution(start);
            threads.Add(new JsonObject { ["id"] = id, ["name"] = $"#{id} {Snapshot.Text(start, "origin")} {Snapshot.Text(start, "user")}".TrimEnd() });
        }
        if (threads.Count == 0)
            threads.Add(new JsonObject { ["id"] = 0, ["name"] = "recording" });
        return threads;
    }

    /// <summary>The recorded package frames of the thread's latest line at or before the current position.</summary>
    private JsonObject StackTrace(int thread)
    {
        var frames = new JsonArray();
        var index = Snapshot.Execution(Current) == thread ? _position : Previous(_position + 1, e => Snapshot.Execution(e) == thread) ?? -1;
        if (index >= 0)
        {
            var e = Events[index];
            var recorded = e.TryGetProperty("frames", out var list) ? list.EnumerateArray().ToList() : [];
            for (var i = 0; i < recorded.Count; i++)
            {
                var frame = recorded[i];
                var line = i == 0 && e.TryGetProperty("line", out var own) ? own.GetInt32() : frame.GetProperty("line").GetInt32();
                var file = (i == 0 ? Snapshot.Text(e, "file") : null) ?? Snapshot.Text(frame, "file");
                var node = new JsonObject
                {
                    ["id"] = index * 100 + i,
                    ["name"] = $"{Snapshot.Text(frame, "type")}.{Snapshot.Text(frame, "method")}",
                    ["line"] = Math.Max(line, 0),
                    ["column"] = 1,
                };
                if (Resolve(file) is { } path)
                    node["source"] = new JsonObject { ["name"] = Path.GetFileName(path), ["path"] = path };
                frames.Add(node);
            }
        }
        return new JsonObject { ["stackFrames"] = frames, ["totalFrames"] = frames.Count };
    }

    private JsonArray Scopes(int frameId)
    {
        var index = frameId / 100;
        var scopes = new JsonArray();
        if (index < 0 || index >= Events.Count || frameId % 100 != 0)
            return scopes;
        var e = Events[index];
        if (Snapshot.Kind(e) == "exception")
        {
            scopes.Add(Scope("Exception", Handle(e)));
        }
        else if (e.TryGetProperty("values", out var values))
        {
            scopes.Add(Scope("Locals", Handle(values)));
        }
        return scopes;
    }

    private static JsonObject Scope(string name, int reference) => new() { ["name"] = name, ["variablesReference"] = reference, ["expensive"] = false };

    private int Handle(JsonElement element)
    {
        var id = _handles.Count + 1;
        _handles[id] = element;
        return id;
    }

    private JsonArray Variables(int reference)
    {
        var result = new JsonArray();
        if (!_handles.TryGetValue(reference, out var element))
            return result;
        if (element.ValueKind == JsonValueKind.Object && Snapshot.Kind(element) == "exception")
        {
            result.Add(new JsonObject { ["name"] = "type", ["value"] = Snapshot.Text(element, "type"), ["variablesReference"] = 0 });
            result.Add(new JsonObject { ["name"] = "message", ["value"] = Snapshot.Text(element, "message"), ["variablesReference"] = 0 });
            return result;
        }
        var items = element.ValueKind == JsonValueKind.Array ? element : element.TryGetProperty("c", out var children) ? children : default;
        if (items.ValueKind == JsonValueKind.Array)
            foreach (var item in items.EnumerateArray())
                result.Add(Variable(item, Snapshot.Text(item, "n") ?? "?"));
        return result;
    }

    private JsonObject Variable(JsonElement value, string name) => new()
    {
        ["name"] = name,
        ["result"] = Snapshot.Text(value, "v") ?? string.Empty,
        ["value"] = Snapshot.Text(value, "v") ?? string.Empty,
        ["type"] = Snapshot.Text(value, "t"),
        ["variablesReference"] = value.TryGetProperty("c", out var children) && children.GetArrayLength() > 0 ? Handle(value) : 0,
    };

    /// <summary>A recorded variable by name, or a dotted path through its recorded members.</summary>
    private static JsonElement? Evaluate(string expression, JsonElement at)
    {
        if (at.ValueKind != JsonValueKind.Object || !at.TryGetProperty("values", out var values))
            return null;
        JsonElement? node = null;
        var children = values;
        foreach (var part in expression.Trim().Split('.'))
        {
            node = children.ValueKind == JsonValueKind.Array ? children.EnumerateArray().FirstOrDefault(v => Snapshot.Text(v, "n") == part) : default;
            if (node is not { ValueKind: JsonValueKind.Object } found)
                return null;
            children = found.TryGetProperty("c", out var inner) ? inner : default;
        }
        return node;
    }

    /// <summary>
    /// The local file for a recorded source path: the same path if it exists, otherwise the file under the source root whose
    /// path ends the same way (the package was built on another machine).
    /// </summary>
    private string? Resolve(string? recorded)
    {
        if (string.IsNullOrEmpty(recorded)) return null;
        if (_sources.TryGetValue(recorded, out var known)) return known;
        string? found = File.Exists(recorded) ? recorded : null;
        if (found is null && _sourceRoot is { } root && Directory.Exists(root))
        {
            var parts = recorded.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            var candidates = Directory.EnumerateFiles(root, parts[^1], SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                .ToList();
            found = candidates.OrderByDescending(c => CommonSuffix(c.Replace('\\', '/').Split('/'), parts)).FirstOrDefault();
        }
        return _sources[recorded] = found ?? recorded;
    }

    private static int CommonSuffix(string[] a, string[] b)
    {
        var n = 0;
        while (n < a.Length && n < b.Length && string.Equals(a[^(n + 1)], b[^(n + 1)], StringComparison.OrdinalIgnoreCase)) n++;
        return n;
    }

    private Task OutputAsync(string text) => EventAsync("output", new JsonObject { ["category"] = "console", ["output"] = text + "\n" });

    private Task RespondAsync(JsonNode request, JsonObject? body = null, bool success = true, string? message = null)
    {
        var response = new JsonObject
        {
            ["type"] = "response",
            ["request_seq"] = request["seq"]?.GetValue<int>() ?? 0,
            ["command"] = request["command"]?.GetValue<string>(),
            ["success"] = success,
        };
        if (message is not null) response["message"] = message;
        if (body is not null) response["body"] = body;
        return WriteAsync(response);
    }

    private Task EventAsync(string name, JsonObject? body = null)
    {
        var message = new JsonObject { ["type"] = "event", ["event"] = name };
        if (body is not null) message["body"] = body;
        return WriteAsync(message);
    }

    private async Task WriteAsync(JsonObject message)
    {
        message["seq"] = ++_sequence;
        var json = Encoding.UTF8.GetBytes(message.ToJsonString());
        var header = Encoding.ASCII.GetBytes($"Content-Length: {json.Length}\r\n\r\n");
        await output.WriteAsync(header);
        await output.WriteAsync(json);
        await output.FlushAsync();
        log?.WriteLine($"-> {message.ToJsonString()}");
    }

    /// <summary>One message: <c>Content-Length</c> headers, a blank line, then the JSON body.</summary>
    private async Task<JsonNode?> ReadAsync(CancellationToken cancellationToken)
    {
        var length = -1;
        while (true)
        {
            var line = await ReadLineAsync(cancellationToken);
            if (line is null) return null;
            if (line.Length == 0)
            {
                if (length >= 0) break;
                continue;
            }
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                length = int.Parse(line["Content-Length:".Length..].Trim(), System.Globalization.CultureInfo.InvariantCulture);
        }
        var buffer = new byte[length];
        var read = 0;
        while (read < length)
        {
            var count = await input.ReadAsync(buffer.AsMemory(read, length - read), cancellationToken);
            if (count == 0) return null;
            read += count;
        }
        log?.WriteLine($"<- {Encoding.UTF8.GetString(buffer)}");
        return JsonNode.Parse(buffer);
    }

    private async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            if (await input.ReadAsync(one, cancellationToken) == 0)
                return bytes.Count == 0 ? null : Encoding.ASCII.GetString([.. bytes]);
            if (one[0] == '\n')
                return Encoding.ASCII.GetString([.. bytes]).TrimEnd('\r');
            bytes.Add(one[0]);
        }
    }
}
