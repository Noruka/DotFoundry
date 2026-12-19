using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DotFoundry.Cli.Debugging;

public sealed partial class ReplayAdapter
{
    /// <summary>The environment variable read when the attach configuration does not give the session's token.</summary>
    public const string TokenVariable = "DOTFOUNDRY_DEBUG_TOKEN";

    private readonly List<JsonElement> _liveEvents = [];
    private readonly Dictionary<int, int> _stopped = [];
    private readonly SortedDictionary<int, string> _threads = [];
    private LiveConnection? _live;

    /// <summary>Opens the WebSocket to a session (address, token); replaceable so tests can connect without a server.</summary>
    public Func<Uri, string, CancellationToken, Task<LiveConnection>> Connect { get; init; } = LiveConnection.ConnectAsync;

    /// <summary>Opens the connection to a live sandbox session and sends it the breakpoints set so far.</summary>
    private async Task AttachAsync(JsonNode request, JsonObject arguments)
    {
        // dotnet dotfoundry publish --debug writes the session it opened; what launch.json gives wins.
        var saved = SessionFile(arguments["sessionFile"]?.GetValue<string>());
        string? Value(string name) => arguments[name]?.GetValue<string>() is { Length: > 0 } given ? given : saved?[name]?.GetValue<string>();
        var address = Value("address");
        var environment = Value("environment")?.Trim('/');
        var session = Value("session");
        var token = Value("token") ?? Environment.GetEnvironmentVariable(TokenVariable);
        if (string.IsNullOrWhiteSpace(address) || string.IsNullOrWhiteSpace(environment) || !Guid.TryParse(session, out var id))
            throw new CliException(CliErrors.DebugFailed, Texts.T("Give the instance address, the environment (tenant/environment) and the session id to attach (\"address\", \"environment\" and \"session\" in launch.json)."));
        if (string.IsNullOrWhiteSpace(token))
            throw new CliException(CliErrors.DebugFailed, Texts.T("Give the debug session token (\"token\" in launch.json or the {0} environment variable).", TokenVariable));
        _sourceRoot = arguments["sourceRoot"]?.GetValue<string>();
        var uri = LiveConnection.Address(address, environment, id);
        _live = await Connect(uri, token, CancellationToken.None);
        await RespondAsync(request);
        await OutputAsync(Texts.T("Attached to the live debug session {0} in {1}.", id, environment));
        foreach (var (file, lines) in _breakpoints)
            await _live.SendAsync(new JsonObject { ["type"] = "breakpoints", ["file"] = file, ["lines"] = new JsonArray([.. lines.Select(l => (JsonNode)l)]) });
        await _live.SendAsync(new JsonObject { ["type"] = "exceptions", ["enabled"] = _exceptions });
        _ = ReceiveLiveAsync(_live);
    }

    private static JsonObject? SessionFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        if (!File.Exists(path))
            throw new CliException(CliErrors.DebugFailed, Texts.T("The session file '{0}' does not exist: run dotnet dotfoundry publish --debug first.", path));
        try
        {
            return JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
        }
        catch (JsonException ex)
        {
            throw new CliException(CliErrors.DebugFailed, Texts.T("The session file '{0}' cannot be read: {1}", path, ex.Message));
        }
    }

    /// <summary>A request while attached: breakpoints and stepping go to the environment, the rest reads the stops received.</summary>
    private async Task<bool> HandleLiveAsync(JsonNode request, string command, JsonObject arguments)
    {
        var live = _live!;
        var thread = arguments["threadId"]?.GetValue<int>() ?? 0;
        switch (command)
        {
            case "setBreakpoints":
                var source = Path.GetFileName(arguments["source"]?["path"]?.GetValue<string>() ?? string.Empty);
                var lines = (arguments["breakpoints"] as JsonArray ?? []).Select(b => b?["line"]?.GetValue<int>() ?? 0).Where(l => l > 0).ToList();
                _breakpoints[source] = [.. lines];
                await live.SendAsync(new JsonObject { ["type"] = "breakpoints", ["file"] = source, ["lines"] = new JsonArray([.. lines.Select(l => (JsonNode)l)]) });
                await RespondAsync(request, new JsonObject { ["breakpoints"] = new JsonArray([.. lines.Select(l => (JsonNode)new JsonObject { ["verified"] = true, ["line"] = l })]) });
                return true;
            case "setExceptionBreakpoints":
                _exceptions = (arguments["filters"] as JsonArray ?? []).Any(f => f?.GetValue<string>() == "all");
                await live.SendAsync(new JsonObject { ["type"] = "exceptions", ["enabled"] = _exceptions });
                await RespondAsync(request);
                return true;
            case "configurationDone":
                await RespondAsync(request);
                return true;
            case "threads":
                var threads = new JsonArray([.. _threads.Select(t => (JsonNode)new JsonObject { ["id"] = t.Key, ["name"] = t.Value })]);
                if (threads.Count == 0)
                    threads.Add(new JsonObject { ["id"] = 0, ["name"] = Texts.T("Waiting for the session") });
                await RespondAsync(request, new JsonObject { ["threads"] = threads });
                return true;
            case "stackTrace":
                if (_stopped.TryGetValue(thread, out var index))
                    _position = index;
                await RespondAsync(request, _stopped.ContainsKey(thread) ? StackTrace(thread) : new JsonObject { ["stackFrames"] = new JsonArray(), ["totalFrames"] = 0 });
                return true;
            case "continue" or "next" or "stepIn" or "stepOut":
                if (_stopped.Remove(thread))
                    await live.SendAsync(new JsonObject { ["type"] = command, ["exec"] = thread });
                await RespondAsync(request, command == "continue" ? new JsonObject { ["allThreadsContinued"] = false } : null);
                return true;
            case "pause":
                await live.SendAsync(new JsonObject { ["type"] = "pause" });
                await RespondAsync(request);
                return true;
            case "stepBack" or "reverseContinue":
                await RespondAsync(request, success: false, message: Texts.T("A live session cannot go back; replay its snapshot for that."));
                return true;
            case "disconnect" or "terminate":
                await live.DisposeAsync();
                await RespondAsync(request);
                if (command == "terminate") await EventAsync("terminated");
                return command != "disconnect";
            default:
                return await HandleAsync(request, command, arguments);
        }
    }

    private async Task ReceiveLiveAsync(LiveConnection live)
    {
        try
        {
            await foreach (var message in live.ReadAllAsync())
            {
                await _state.WaitAsync();
                try
                {
                    await OnLiveAsync(message);
                }
                finally
                {
                    _state.Release();
                }
            }
        }
        catch (Exception ex) when (ex is WebSocketException or JsonException or IOException or OperationCanceledException or ObjectDisposedException)
        {
            await _state.WaitAsync();
            try
            {
                await OutputAsync(Texts.T("The connection to the environment was lost: {0}", ex.Message));
            }
            finally
            {
                _state.Release();
            }
        }
        await _state.WaitAsync();
        try
        {
            await EventAsync("terminated");
        }
        finally
        {
            _state.Release();
        }
    }

    private async Task OnLiveAsync(JsonObject message)
    {
        var execution = message["exec"]?.GetValue<int>() ?? 0;
        switch (message["type"]?.GetValue<string>())
        {
            case "started":
                _threads[execution] = $"#{execution} {message["entry"]?.GetValue<string>()}".TrimEnd();
                await EventAsync("thread", new JsonObject { ["reason"] = "started", ["threadId"] = execution });
                break;
            case "ended":
                _threads.Remove(execution);
                _stopped.Remove(execution);
                await EventAsync("thread", new JsonObject { ["reason"] = "exited", ["threadId"] = execution });
                break;
            case "stopped":
                if (message["event"] is not JsonObject recorded)
                    break;
                using (var document = JsonDocument.Parse(recorded.ToJsonString()))
                    _liveEvents.Add(document.RootElement.Clone());
                _stopped[execution] = _liveEvents.Count - 1;
                _threads.TryAdd(execution, $"#{execution}");
                var reason = message["reason"]?.GetValue<string>() ?? "breakpoint";
                var body = new JsonObject { ["reason"] = reason, ["threadId"] = execution, ["allThreadsStopped"] = false };
                if (reason == "exception")
                    body["text"] = $"{recorded["type"]?.GetValue<string>()}: {recorded["message"]?.GetValue<string>()}";
                await EventAsync("stopped", body);
                break;
            case "resumed":
                _stopped.Remove(execution);
                await OutputAsync(Texts.T("Execution {0} went on by itself: it was stopped for too long.", execution));
                await EventAsync("continued", new JsonObject { ["threadId"] = execution, ["allThreadsContinued"] = false });
                break;
            case "output":
                await OutputAsync(message["text"]?.GetValue<string>() ?? string.Empty);
                break;
            case "closed":
                await OutputAsync(Texts.T("The debug session was closed."));
                break;
        }
    }
}

/// <summary>The WebSocket to a live sandbox debug session (<c>/{tenant}/{environment}/_debug/{session}</c>).</summary>
public sealed class LiveConnection : IAsyncDisposable
{
    /// <summary>The header with the session's token.</summary>
    public const string HeaderName = "DotFoundry-Debug";

    private readonly WebSocket _socket;
    private readonly SemaphoreSlim _send = new(1, 1);

    public LiveConnection(WebSocket socket) => _socket = socket;

    /// <summary>The WebSocket address of a session: <c>https</c> becomes <c>wss</c>, <c>http</c> becomes <c>ws</c>.</summary>
    public static Uri Address(string instance, string environment, Guid session)
    {
        var builder = new UriBuilder(instance.TrimEnd('/'));
        builder.Scheme = builder.Scheme switch { "https" => "wss", "http" => "ws", _ => builder.Scheme };
        builder.Path = $"{builder.Path.TrimEnd('/')}/{environment.Trim('/')}/_debug/{session}";
        return builder.Uri;
    }

    public static async Task<LiveConnection> ConnectAsync(Uri address, string token, CancellationToken cancellationToken)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader(HeaderName, token);
        socket.Options.CollectHttpResponseDetails = true;
        try
        {
            await socket.ConnectAsync(address, cancellationToken);
        }
        catch (WebSocketException ex)
        {
            var status = socket.HttpStatusCode;
            socket.Dispose();
            throw new CliException(CliErrors.DebugFailed, status == 0
                ? Texts.T("Could not connect to {0}: {1}", address, ex.Message)
                : Texts.T("The environment refused the debugger ({0}): check the session id, its token and that it is a live sandbox session.", (int)status));
        }
        return new LiveConnection(socket);
    }

    public async Task SendAsync(JsonObject message)
    {
        if (_socket.State != WebSocketState.Open) return;
        await _send.WaitAsync();
        try
        {
            await _socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None);
        }
        finally
        {
            _send.Release();
        }
    }

    public async IAsyncEnumerable<JsonObject> ReadAllAsync()
    {
        var buffer = new byte[64 * 1024];
        var message = new MemoryStream();
        while (_socket.State == WebSocketState.Open)
        {
            var result = await _socket.ReceiveAsync(buffer, CancellationToken.None);
            if (result.MessageType == WebSocketMessageType.Close)
                yield break;
            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage)
                continue;
            var node = JsonNode.Parse(message.GetBuffer().AsSpan(0, (int)message.Length));
            message.SetLength(0);
            if (node is JsonObject json)
                yield return json;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_socket.State == WebSocketState.Open)
        {
            try
            {
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "detached", CancellationToken.None);
            }
            catch (WebSocketException)
            {
            }
        }
        _socket.Dispose();
    }
}
