using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using DotFoundry.Runtime.Environments;
using Microsoft.Extensions.Logging;

namespace DotFoundry.Runtime.Debugging;

/// <summary>
/// The live side of a sandbox debug session: an attached debugger (<c>dotnet dotfoundry debug --dap</c> over the
/// <c>/_debug</c> WebSocket) sets breakpoints, and an execution of the session that reaches one blocks its own thread
/// until the debugger continues or steps. Nothing else in the environment waits. The debugger only reads: it sees the
/// values the probe recorded at the stop and cannot change them, jump or evaluate expressions.
/// </summary>
/// <remarks>
/// Limits: at most <see cref="DebuggingOptions.LiveStopsPerEnvironment"/> stopped executions per environment and
/// <see cref="DebuggingOptions.LiveStopsPerInstance"/> per process (beyond them a line runs on and <c>DF0451</c> is
/// logged); a stop continues by itself after <see cref="DebuggingOptions.LiveAutoContinueMinutes"/>. Detaching or closing
/// the session resumes every stopped execution.
/// </remarks>
public sealed class LiveDebugger
{
    private static readonly object Limits = new();
    private static readonly Dictionary<EnvironmentRuntime, int> StoppedPerEnvironment = [];
    private static int _stoppedInInstance;

    private readonly object _gate = new();
    private readonly ActiveDebugSession _session;
    private readonly DebuggingOptions _options;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<int, Stop> _stops = new();
    private readonly ConcurrentDictionary<int, Step> _steps = new();
    private Dictionary<string, HashSet<int>> _breakpoints = new(StringComparer.OrdinalIgnoreCase);
    private Channel<string>? _outgoing;
    private bool _exceptions;
    private bool _pause;
    private bool _closed;
    private bool _warned;

    internal LiveDebugger(ActiveDebugSession session, DebuggingOptions options, ILogger logger)
    {
        _session = session;
        _options = options;
        _logger = logger;
    }

    /// <summary>Whether a debugger is attached.</summary>
    public bool Attached
    {
        get { lock (_gate) return _outgoing is not null; }
    }

    /// <summary>The breakpoints the attached debugger set: source file name and lines.</summary>
    public IReadOnlyDictionary<string, HashSet<int>> Breakpoints
    {
        get { lock (_gate) return _breakpoints; }
    }

    /// <summary>The executions stopped now.</summary>
    public int Stopped => _stops.Count;

    /// <summary>
    /// Serves an attached debugger until it disconnects, the session closes or <paramref name="cancellationToken"/> is
    /// cancelled. Only one debugger can be attached at a time (<c>DF0452</c>).
    /// </summary>
    public async Task AttachAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var outgoing = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
        lock (_gate)
        {
            if (_closed || _outgoing is not null)
                throw new InvalidOperationException($"A debugger is already attached to this session or it is closed. ({LiveDebugErrors.AttachRejected})");
            _outgoing = outgoing;
        }
        _logger.LogInformation("Debugger attached to live debug session {Session}.", _session.Id);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var sending = SendLoopAsync(socket, outgoing.Reader, stop.Token);
        var receiving = Task.CompletedTask;
        try
        {
            Send(new JsonObject
            {
                ["type"] = "attached",
                ["session"] = _session.Id.ToString(),
                ["environment"] = _session.Environment.Name,
                ["description"] = _session.Row.Description,
            });
            receiving = ReceiveLoopAsync(socket, stop.Token);
            // The debugger left, or the session closed (its last message sent).
            await Task.WhenAny(receiving, sending);
        }
        finally
        {
            Detach(outgoing);
            await stop.CancelAsync();
            foreach (var loop in new[] { sending, receiving })
            {
                try
                {
                    await loop;
                }
                catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
                {
                }
            }
            if (socket.State == WebSocketState.Open)
            {
                try
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "closed", CancellationToken.None);
                }
                catch (WebSocketException)
                {
                }
            }
            _logger.LogInformation("Debugger detached from live debug session {Session}.", _session.Id);
        }
    }

    /// <summary>The session closed: the debugger is told and every stopped execution goes on.</summary>
    internal void Close()
    {
        Channel<string>? outgoing;
        lock (_gate)
        {
            _closed = true;
            outgoing = _outgoing;
        }
        if (outgoing is not null)
        {
            outgoing.Writer.TryWrite(Json(new JsonObject { ["type"] = "closed" }));
            outgoing.Writer.TryComplete();
        }
        ResumeAll();
    }

    internal void Started(int execution, string? entry) => Send(new JsonObject { ["type"] = "started", ["exec"] = execution, ["entry"] = entry });

    internal void Ended(int execution)
    {
        _steps.TryRemove(execution, out _);
        Send(new JsonObject { ["type"] = "ended", ["exec"] = execution });
    }

    /// <summary>A line was reached; stops if a breakpoint, a step or a pause asks for it.</summary>
    internal void OnHit(int execution, ProbePoint point, int depth, string? json)
    {
        if (json is null || !Attached)
            return;
        var reason = StepReason(execution, depth);
        if (reason is null)
        {
            lock (_gate)
            {
                if (_pause)
                {
                    _pause = false;
                    reason = "pause";
                }
                else if (_breakpoints.TryGetValue(Path.GetFileName(point.Document ?? string.Empty), out var lines)
                    && lines.Any(l => l >= point.Line && l <= Math.Max(point.Line, point.EndLine)))
                {
                    reason = "breakpoint";
                }
            }
        }
        if (reason is not null)
            Wait(execution, reason, depth, json);
    }

    /// <summary>An exception was thrown in package code; stops if the debugger asked to break on exceptions.</summary>
    internal void OnThrown(int execution, int depth, string? json)
    {
        if (json is null || !Attached)
            return;
        lock (_gate)
            if (!_exceptions) return;
        Wait(execution, "exception", depth, json);
    }

    private string? StepReason(int execution, int depth)
    {
        if (!_steps.TryGetValue(execution, out var step))
            return null;
        var stops = step.Kind switch
        {
            "stepIn" => true,
            "stepOut" => depth < step.Depth,
            _ => depth <= step.Depth,
        };
        if (!stops)
            return null;
        _steps.TryRemove(execution, out _);
        return "step";
    }

    private void Wait(int execution, string reason, int depth, string json)
    {
        var environment = _session.Environment;
        lock (Limits)
        {
            var here = StoppedPerEnvironment.GetValueOrDefault(environment);
            if (here >= _options.LiveStopsPerEnvironment || _stoppedInInstance >= _options.LiveStopsPerInstance)
            {
                if (!_warned)
                {
                    _warned = true;
                    _logger.LogWarning("Live debug session {Session} did not stop execution {Execution}: {Here} executions are stopped in {Environment} and {Instance} in the instance. ({Code})",
                        _session.Id, execution, here, environment.Name, _stoppedInInstance, LiveDebugErrors.TooManyStops);
                }
                Send(new JsonObject { ["type"] = "output", ["text"] = $"Execution {execution} did not stop: too many executions are stopped. ({LiveDebugErrors.TooManyStops})" });
                return;
            }
            StoppedPerEnvironment[environment] = here + 1;
            _stoppedInInstance++;
        }
        var stop = new Stop(depth);
        _stops[execution] = stop;
        try
        {
            Send(new JsonObject { ["type"] = "stopped", ["reason"] = reason, ["exec"] = execution, ["event"] = JsonNode.Parse(json) });
            if (!Attached || !stop.Gate.Wait(TimeSpan.FromMinutes(Math.Max(1, _options.LiveAutoContinueMinutes))))
            {
                _steps.TryRemove(execution, out _);
                Send(new JsonObject { ["type"] = "resumed", ["exec"] = execution, ["reason"] = "timeout" });
            }
        }
        finally
        {
            _stops.TryRemove(execution, out _);
            stop.Gate.Dispose();
            lock (Limits)
            {
                var left = StoppedPerEnvironment.GetValueOrDefault(environment) - 1;
                if (left <= 0) StoppedPerEnvironment.Remove(environment);
                else StoppedPerEnvironment[environment] = left;
                _stoppedInInstance--;
            }
        }
    }

    private void Handle(JsonObject command)
    {
        var type = command["type"]?.GetValue<string>();
        switch (type)
        {
            case "breakpoints":
                var file = Path.GetFileName(command["file"]?.GetValue<string>() ?? string.Empty);
                var lines = command["lines"]?.AsArray().Select(l => l!.GetValue<int>()).ToHashSet() ?? [];
                lock (_gate)
                {
                    var copy = new Dictionary<string, HashSet<int>>(_breakpoints, StringComparer.OrdinalIgnoreCase);
                    if (lines.Count == 0) copy.Remove(file);
                    else copy[file] = lines;
                    _breakpoints = copy;
                }
                break;
            case "exceptions":
                lock (_gate)
                    _exceptions = command["enabled"]?.GetValue<bool>() == true;
                break;
            case "pause":
                lock (_gate)
                    _pause = true;
                break;
            case "continue" or "next" or "stepIn" or "stepOut":
                var execution = command["exec"]?.GetValue<int>() ?? 0;
                if (!_stops.TryGetValue(execution, out var stop))
                    break;
                if (type == "continue") _steps.TryRemove(execution, out _);
                else _steps[execution] = new Step(type, stop.Depth);
                Resume(stop);
                break;
        }
    }

    private async Task ReceiveLoopAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        var message = new MemoryStream();
        while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
        {
            var result = await socket.ReceiveAsync(buffer, cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
                return;
            message.Write(buffer, 0, result.Count);
            // A debugger only sends small commands; a larger message ends the connection.
            if (message.Length > 1024 * 1024)
                return;
            if (!result.EndOfMessage)
                continue;
            try
            {
                if (JsonNode.Parse(message.GetBuffer().AsSpan(0, (int)message.Length)) is JsonObject command)
                    Handle(command);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
            {
                Send(new JsonObject { ["type"] = "output", ["text"] = "Unknown command: " + ex.Message });
            }
            message.SetLength(0);
        }
    }

    private static async Task SendLoopAsync(WebSocket socket, ChannelReader<string> reader, CancellationToken cancellationToken)
    {
        await foreach (var text in reader.ReadAllAsync(cancellationToken))
            await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, cancellationToken);
    }

    private void Detach(Channel<string> outgoing)
    {
        lock (_gate)
        {
            if (_outgoing != outgoing) return;
            _outgoing = null;
            _breakpoints = new(StringComparer.OrdinalIgnoreCase);
            _exceptions = false;
            _pause = false;
        }
        outgoing.Writer.TryComplete();
        ResumeAll();
    }

    private void ResumeAll()
    {
        _steps.Clear();
        foreach (var stop in _stops.Values)
            Resume(stop);
    }

    private static void Resume(Stop stop)
    {
        try
        {
            stop.Gate.Set();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void Send(JsonObject message)
    {
        Channel<string>? outgoing;
        lock (_gate)
            outgoing = _outgoing;
        outgoing?.Writer.TryWrite(Json(message));
    }

    private static string Json(JsonObject message) => message.ToJsonString();

    private sealed class Stop(int depth)
    {
        public int Depth { get; } = depth;

        public ManualResetEventSlim Gate { get; } = new(false);
    }

    private sealed record Step(string Kind, int Depth);
}
