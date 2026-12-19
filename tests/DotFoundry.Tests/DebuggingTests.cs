using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Runtime.Debugging;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Session debugging: instrumented packages behave like the original, a debug session records only the executions it
/// targets (lines, variables, exceptions), and its snapshot is saved encrypted and downloaded only by its owner.
/// </summary>
[Collection(DebugProbeCollection.Name)]
public class DebuggingTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string Prefix = "[assembly: System.Reflection.AssemblyVersion(\"1.0.0\")]\n";

    private const string Source = """
        namespace Probe.Sample;

        public static class Calculator
        {
            public static int Sum(int[] values)
            {
                var total = 0;
                foreach (var value in values)
                {
                    if (value < 0) continue;
                    total += value;
                }
                return total;
            }

            public static string Guarded(int value)
            {
                try
                {
                    if (value == 0) throw new InvalidOperationException("zero");
                    return "ok " + value;
                }
                catch (InvalidOperationException ex) when (ex.Message == "zero")
                {
                    return "caught";
                }
                finally
                {
                    value++;
                }
            }

            public static int Switch(int value)
            {
                switch (value)
                {
                    case 1: return 10;
                    case 2: return 20;
                    default: return -1;
                }
            }

            public static async System.Threading.Tasks.Task<int> Async(int value)
            {
                var doubled = value * 2;
                await System.Threading.Tasks.Task.Yield();
                var tripled = doubled + value;
                return tripled;
            }

            public static int Lambda(int factor)
            {
                Func<int, int> scale = x => x * factor;
                return scale(3);
            }

            public static int Iterate(int count)
            {
                var sum = 0;
                foreach (var number in Numbers(count)) sum += number;
                return sum;
            }

            private static System.Collections.Generic.IEnumerable<int> Numbers(int count)
            {
                for (var i = 0; i < count; i++) yield return i;
            }

            public static string Echo<T>(T value)
            {
                var copy = value;
                return copy?.ToString() ?? "";
            }

            public static int Swap(int start)
            {
                var a = start;
                var r = Swap(ref a, out var b);
                return r * 100 + a * 10 + b;
            }

            private static int Swap(ref int a, out int b)
            {
                b = a;
                a = a + 1;
                return a + b;
            }

            public static int SpanSum(int[] values)
            {
                Span<int> span = values;
                var sum = 0;
                foreach (var v in span) sum += v;
                return sum;
            }

            public static int Point(int x)
            {
                var point = new Pt(x);
                return point.Twice();
            }

            public static int Construct(int x) => new Derived(x).Value;
        }

        public struct Pt
        {
            public int X;
            public Pt(int x) { X = x; }
            public int Twice() { var r = X * 2; return r; }
        }

        public class Base
        {
            public int Value;
            public Base(int v) { Value = v; }
        }

        public class Derived : Base
        {
            private readonly int _extra = 5;
            public Derived(int v) : base(v + 1) { Value += _extra; }
        }
        """;

    private static readonly (string Method, object?[] Arguments)[] Calls =
    [
        ("Sum", [new[] { 1, -2, 3, 4 }]),
        ("Guarded", [0]),
        ("Guarded", [7]),
        ("Switch", [2]),
        ("Switch", [9]),
        ("Lambda", [4]),
        ("Iterate", [5]),
        ("Swap", [3]),
        ("SpanSum", [new[] { 2, 3 }]),
        ("Point", [21]),
        ("Construct", [1]),
    ];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Instrumented_code_runs_like_the_original(bool optimize)
    {
        var name = optimize ? "Probe.Release" : "Probe.Debug";
        var image = DynamicAssembly.CompileBytes("probe.sample", Source, name, embedPdb: true, optimize: optimize);
        var assemblies = new Dictionary<string, byte[]> { [name] = image };
        var plain = new ExtensionLoadContext(name + ":plain", "probe.sample", assemblies).LoadExtension();
        var context = new ExtensionLoadContext(name + ":debug", "probe.sample", assemblies) { Instrument = true };
        var instrumented = context.LoadExtension();
        Assert.Equal([name], context.Instrumentation!.Instrumented);
        Assert.Empty(context.Instrumentation.Skipped);

        // Armed, every line builds its values and calls the probe, which finds no debug session and returns.
        var armed = DebugProbe.Armed;
        DebugProbe.Armed = true;
        try
        {
            foreach (var (method, arguments) in Calls)
                Assert.Equal(Invoke(plain, method, arguments), Invoke(instrumented, method, arguments));
            Assert.Equal(Invoke(plain, "Echo", ["x"], typeof(string)), Invoke(instrumented, "Echo", ["x"], typeof(string)));
            Assert.Equal(Invoke(plain, "Echo", [5], typeof(int)), Invoke(instrumented, "Echo", [5], typeof(int)));
            Assert.Equal(await (Task<int>)Invoke(plain, "Async", [5])!, await (Task<int>)Invoke(instrumented, "Async", [5])!);
        }
        finally
        {
            DebugProbe.Armed = armed;
        }
    }

    [Fact]
    public void A_package_without_symbols_loads_as_it_is()
    {
        var image = DynamicAssembly.CompileBytes("probe.bare", Source, "Probe.Bare");
        var context = new ExtensionLoadContext("Probe.Bare", "probe.bare", new Dictionary<string, byte[]> { ["Probe.Bare"] = image }) { Instrument = true };
        var assembly = context.LoadExtension();
        Assert.Empty(context.Instrumentation!.Instrumented);
        Assert.Equal(["Probe.Bare: no symbols"], context.Instrumentation.Skipped);
        Assert.Equal(6, Invoke(assembly, "Sum", [new[] { 1, 2, 3 }]));
    }

    [Fact]
    public void Generated_names_read_as_the_source()
    {
        Assert.Equal(("Acme.Card", "PostAsync"), ProbeNames.Of("Acme.Card+<PostAsync>d__3", "MoveNext"));
        Assert.Equal(("Acme.Card", "Build (lambda)"), ProbeNames.Of("Acme.Card+<>c", "<Build>b__0_1"));
        Assert.Equal(("Acme.Card", "Lines"), ProbeNames.Of("Acme.Card/<Lines>d__4", "System.Collections.IEnumerator.MoveNext"));
        Assert.Equal("total", ProbeNames.FieldName("<total>5__2"));
        Assert.Equal("this", ProbeNames.FieldName("<>4__this"));
        Assert.Null(ProbeNames.FieldName("<>1__state"));
        Assert.Equal([("Customer.Table.cs", 12), ("Post.cs", 40)], DebugSessions.ParsePoints("src/Customer.Table.cs:12, Post.cs:40; nonsense"));
    }

    [Fact]
    public async Task A_debug_session_records_only_its_requests_and_only_its_owner_downloads_the_snapshot()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero));
        await using var provider = PlatformServices.Build(pg, clock, services => services.AddDotFoundryDebugging());
        var registry = await PlatformServices.StartAsync(provider);
        var environment = registry.Default;
        await InstallProbeAsync(provider, environment, "probe.sample", "Probe.Pkg");
        var sessions = provider.GetRequiredService<DebugSessions>();
        var active = provider.GetRequiredService<SessionRegistry>();

        DebugSession opened;
        Guid owner;
        await using (var page = PlatformServices.Session(provider, environment, PostgresFixture.Company))
        {
            owner = page.ServiceProvider.GetRequiredService<ICurrentUser>().UserId;
            opened = await page.ServiceProvider.GetRequiredService<DebugSessionService>()
                .OpenApiAsync(new DebugApiOptions { Description = "Sum", CaptureSql = true }, headerOnly: true, CancellationToken.None);
        }
        Assert.True(DebugProbe.Armed);
        Assert.Equal(DebugTarget.ApiHeader, opened.Target);

        // A request with the header is recorded; one without it is not.
        await RunRequestAsync(provider, environment, active, "with-header", opened.Token, calculator =>
        {
            Assert.Equal(8, calculator.GetMethod("Sum")!.Invoke(null, [new[] { 1, -2, 3, 4 }]));
            Assert.Equal("caught", calculator.GetMethod("Guarded")!.Invoke(null, [0]));
        });
        await RunRequestAsync(provider, environment, active, "without-header", null, calculator => calculator.GetMethod("Switch")!.Invoke(null, [2]));
        Assert.Contains("with-header", sessions.Find(opened.SystemId)!.Bound);
        Assert.True(await sessions.CloseAsync(opened.SystemId));
        Assert.False(DebugProbe.Armed);

        await Assert.ThrowsAsync<DotFoundry.Security.PermissionDeniedException>(() => sessions.DownloadAsync(environment, opened.SystemId, Guid.NewGuid()));
        var (fileName, snapshot) = await sessions.DownloadAsync(environment, opened.SystemId, owner);
        Assert.EndsWith(".dfsnap", fileName);
        using var zip = new ZipArchive(new MemoryStream(snapshot));
        using var manifest = JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
        Assert.Equal(1, manifest.RootElement.GetProperty("executions").GetInt32());
        Assert.Equal("Probe.Pkg", manifest.RootElement.GetProperty("assemblies")[0].GetProperty("name").GetString());
        using var methods = JsonDocument.Parse(zip.GetEntry("methods.json")!.Open());
        var sum = methods.RootElement.GetProperty("methods").EnumerateArray().First(m => m.GetProperty("name").GetString() == "Sum");
        Assert.Equal("Probe.Sample.Calculator", sum.GetProperty("type").GetString());
        Assert.Equal("/src/Probe.Pkg/Code.cs", sum.GetProperty("points")[0].GetProperty("document").GetString());
        var events = new StreamReader(zip.GetEntry("events.jsonl")!.Open()).ReadToEnd()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement).ToList();
        Assert.Equal("start", events[0].GetProperty("kind").GetString());
        Assert.Equal("end", events[^1].GetProperty("kind").GetString());
        var hits = events.Where(e => e.GetProperty("kind").GetString() == "hit").ToList();
        Assert.All(hits, h => Assert.Equal(1, h.GetProperty("exec").GetInt32()));
        Assert.DoesNotContain(hits, h => h.GetProperty("method").GetInt32() == MethodId(methods, "Switch"));
        // The last line of Sum sees the total of the positive values, and its frame points to the source.
        var last = hits.Last(h => h.GetProperty("method").GetInt32() == sum.GetProperty("id").GetInt32());
        Assert.Equal("8", Value(last, "total"));
        Assert.Equal("Sum", last.GetProperty("frames")[0].GetProperty("method").GetString());
        Assert.Equal(last.GetProperty("line").GetInt32(), last.GetProperty("frames")[0].GetProperty("line").GetInt32());
        var thrown = Assert.Single(events, e => e.GetProperty("kind").GetString() == "exception");
        Assert.Equal("System.InvalidOperationException", thrown.GetProperty("type").GetString());
        Assert.Equal("Guarded", thrown.GetProperty("frames")[0].GetProperty("method").GetString());

        await ReplayAsync(snapshot, events, last);

        // The snapshot is kept for a week, then deleted; the session row stays.
        clock.Advance(TimeSpan.FromDays(8));
        await sessions.PurgeAsync(CancellationToken.None);
        await Assert.ThrowsAsync<DotFoundry.Tables.PlatformException>(() => sessions.DownloadAsync(environment, opened.SystemId, owner));
        await using var check = PlatformServices.Session(provider, environment, null);
        await using var context = await check.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
        var row = await context.Set<DebugSession>().AsNoTracking().SingleAsync(s => s.SystemId == opened.SystemId);
        Assert.Equal((DebugSessionStatus.Closed, 1, (DateTimeOffset?)null), (row.Status, row.Executions, row.SnapshotUntil));
    }

    /// <summary>
    /// A live session: VS Code (the tool's adapter) attaches over a WebSocket, sets a breakpoint, and the request that
    /// reaches it waits on its own thread until the debugger steps and continues; the debugger reads the recorded values.
    /// </summary>
    [Fact]
    public async Task A_live_session_stops_the_request_at_the_debugger_breakpoint()
    {
        pg.SkipIfUnavailable();
        Assert.Equal("wss://erp.example.com/base/acme/sandbox/_debug/00000000-0000-0000-0000-000000000001",
            DotFoundry.Cli.Debugging.LiveConnection.Address("https://erp.example.com/base/", "/acme/sandbox/", new Guid("00000000-0000-0000-0000-000000000001")).ToString());
        await using var provider = PlatformServices.Build(pg, TimeProvider.System, services => services.AddDotFoundryDebugging());
        var registry = await PlatformServices.StartAsync(provider);
        var environment = registry.Default;
        await InstallProbeAsync(provider, environment, "probe.live", "Probe.Live");
        var sessions = provider.GetRequiredService<DebugSessions>();
        var active = provider.GetRequiredService<SessionRegistry>();

        Guid owner;
        await using (var page = PlatformServices.Session(provider, environment, PostgresFixture.Company))
        {
            owner = page.ServiceProvider.GetRequiredService<ICurrentUser>().UserId;
            if (environment.Type == DotFoundry.ControlPlane.EnvironmentType.Sandbox)
                throw new InvalidOperationException("The default test environment is expected to be a production one.");
            var refused = await Assert.ThrowsAsync<DotFoundry.Tables.PlatformException>(() => page.ServiceProvider.GetRequiredService<DebugSessionService>()
                .OpenApiAsync(new DebugApiOptions { Live = true }, headerOnly: true, CancellationToken.None));
            Assert.Contains(LiveDebugErrors.NotSandbox, refused.Message);
        }
        var opened = await sessions.OpenAsync(environment, new DebugSessionPlan("Live", owner, "Owner", false, DebugTarget.ApiHeader,
            null, null, null, null, null, 1, null, false, false, TimeSpan.FromMinutes(5), Live: true));
        var live = sessions.Find(opened.SystemId)!.Live!;

        // DynamicAssembly puts eight lines (usings and the extension attribute) before the code.
        var line = (Prefix + Source).Split('\n').ToList().FindIndex(l => l.Contains("total += value;")) + 1 + 8;
        var (server, client) = await WebSocketPairAsync();
        var serving = live.AttachAsync(server, CancellationToken.None);
        var toAdapter = new System.IO.Pipelines.Pipe();
        var fromAdapter = new System.IO.Pipelines.Pipe();
        var adapter = new DotFoundry.Cli.Debugging.ReplayAdapter(toAdapter.Reader.AsStream(), fromAdapter.Writer.AsStream())
        {
            Connect = (_, token, _) => Task.FromResult(token == opened.Token ? new DotFoundry.Cli.Debugging.LiveConnection(client) : throw new InvalidOperationException("wrong token")),
        };
        var running = adapter.RunAsync();
        var dap = new DapClient(toAdapter.Writer.AsStream(), fromAdapter.Reader.AsStream());

        await dap.RequestAsync("initialize", new() { ["adapterID"] = "dotfoundry" });
        await dap.RequestAsync("setBreakpoints", new() { ["source"] = new System.Text.Json.Nodes.JsonObject { ["path"] = "/home/me/Probe.Live/Code.cs" }, ["breakpoints"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["line"] = line }) });
        var attached = await dap.RequestAsync("attach", new() { ["address"] = "https://erp.example.com", ["environment"] = $"{environment.CustomerCode}/{environment.Name}", ["session"] = opened.SystemId.ToString(), ["token"] = opened.Token });
        Assert.True(attached.GetProperty("success").GetBoolean(), attached.ToString());
        await dap.RequestAsync("configurationDone");
        await WaitUntilAsync(() => live.Breakpoints.ContainsKey("Code.cs"));

        var request = Task.Run(() => RunRequestAsync(provider, environment, active, "live-request", opened.Token,
            calculator => Assert.Equal(8, calculator.GetMethod("Sum")!.Invoke(null, [new[] { 1, -2, 3, 4 }])), "Probe.Live"));
        var stopping = dap.EventAsync("stopped");
        await Task.WhenAny(stopping, request);
        Assert.True(stopping.IsCompletedSuccessfully, $"The request did not stop at line {line}: {request.Status} {request.Exception}");
        var stopped = await stopping;
        Assert.Equal("breakpoint", stopped.GetProperty("reason").GetString());
        var thread = stopped.GetProperty("threadId").GetInt32();
        Assert.False(request.IsCompleted);
        Assert.Equal(1, live.Stopped);

        var frame = (await dap.RequestAsync("stackTrace", new() { ["threadId"] = thread })).GetProperty("body").GetProperty("stackFrames")[0];
        Assert.Equal(("Probe.Sample.Calculator.Sum", line), (frame.GetProperty("name").GetString(), frame.GetProperty("line").GetInt32()));
        var frameId = frame.GetProperty("id").GetInt32();
        Assert.Equal("0", (await dap.RequestAsync("evaluate", new() { ["expression"] = "total", ["frameId"] = frameId })).GetProperty("body").GetProperty("result").GetString());
        Assert.Equal("1", (await dap.RequestAsync("evaluate", new() { ["expression"] = "value", ["frameId"] = frameId })).GetProperty("body").GetProperty("result").GetString());
        Assert.False((await dap.RequestAsync("evaluate", new() { ["expression"] = "System.Environment.Exit(1)", ["frameId"] = frameId })).GetProperty("success").GetBoolean());
        Assert.False((await dap.RequestAsync("stepBack", new() { ["threadId"] = thread })).GetProperty("success").GetBoolean());

        // Step over goes to the next line of the same method; continue stops again at the breakpoint (the next value).
        await dap.RequestAsync("next", new() { ["threadId"] = thread });
        Assert.Equal("step", (await dap.EventAsync("stopped")).GetProperty("reason").GetString());
        await dap.RequestAsync("continue", new() { ["threadId"] = thread });
        Assert.Equal("breakpoint", (await dap.EventAsync("stopped")).GetProperty("reason").GetString());
        var second = (await dap.RequestAsync("stackTrace", new() { ["threadId"] = thread })).GetProperty("body").GetProperty("stackFrames")[0].GetProperty("id").GetInt32();
        Assert.Equal("3", (await dap.RequestAsync("evaluate", new() { ["expression"] = "value", ["frameId"] = second })).GetProperty("body").GetProperty("result").GetString());

        // Without breakpoints the request runs to the end; closing the session ends the debugger's connection.
        await dap.RequestAsync("setBreakpoints", new() { ["source"] = new System.Text.Json.Nodes.JsonObject { ["path"] = "/home/me/Probe.Live/Code.cs" }, ["breakpoints"] = new System.Text.Json.Nodes.JsonArray() });
        await WaitUntilAsync(() => live.Breakpoints.Count == 0);
        await dap.RequestAsync("continue", new() { ["threadId"] = thread });
        await request.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(await sessions.CloseAsync(opened.SystemId));
        await serving.WaitAsync(TimeSpan.FromSeconds(30));
        await dap.EventAsync("terminated");
        Assert.False(live.Attached);
        Assert.Equal(0, live.Stopped);
        await dap.RequestAsync("disconnect");
        await running.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++)
            await Task.Delay(50);
        Assert.True(condition());
    }

    /// <summary>Two ends of a WebSocket over a loopback TCP connection.</summary>
    private static async Task<(System.Net.WebSockets.WebSocket Server, System.Net.WebSockets.WebSocket Client)> WebSocketPairAsync()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var accepting = listener.AcceptTcpClientAsync();
        var connecting = new System.Net.Sockets.TcpClient();
        await connecting.ConnectAsync(System.Net.IPAddress.Loopback, ((System.Net.IPEndPoint)listener.LocalEndpoint).Port);
        var accepted = await accepting;
        listener.Stop();
        return (System.Net.WebSockets.WebSocket.CreateFromStream(accepted.GetStream(), isServer: true, null, TimeSpan.FromSeconds(30)),
            System.Net.WebSockets.WebSocket.CreateFromStream(connecting.GetStream(), isServer: false, null, TimeSpan.FromSeconds(30)));
    }

    /// <summary>VS Code's side of the Debug Adapter Protocol: framed requests, and responses and events read as they come.</summary>
    internal sealed class DapClient(Stream input, Stream output)
    {
        private readonly List<JsonElement> _pending = [];
        private int _sequence;

        public async Task<JsonElement> RequestAsync(string command, System.Text.Json.Nodes.JsonObject? arguments = null)
        {
            var seq = ++_sequence;
            var request = new System.Text.Json.Nodes.JsonObject { ["seq"] = seq, ["type"] = "request", ["command"] = command };
            if (arguments is not null) request["arguments"] = arguments;
            var body = System.Text.Encoding.UTF8.GetBytes(request.ToJsonString());
            await input.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
            await input.WriteAsync(body);
            await input.FlushAsync();
            return await NextAsync(m => m.GetProperty("type").GetString() == "response" && m.GetProperty("request_seq").GetInt32() == seq);
        }

        public Task<JsonElement> EventAsync(string name)
            => NextAsync(m => m.GetProperty("type").GetString() == "event" && m.GetProperty("event").GetString() == name).ContinueWith(t => t.Result.TryGetProperty("body", out var body) ? body : default);

        private async Task<JsonElement> NextAsync(Func<JsonElement, bool> match)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (true)
            {
                var index = _pending.FindIndex(m => match(m));
                if (index >= 0)
                {
                    var found = _pending[index];
                    _pending.RemoveAt(index);
                    return found;
                }
                _pending.Add(await ReadAsync(timeout.Token));
            }
        }

        private async Task<JsonElement> ReadAsync(CancellationToken cancellationToken)
        {
            var header = new List<byte>();
            var one = new byte[1];
            while (!(header.Count >= 4 && header[^4] == '\r' && header[^3] == '\n' && header[^2] == '\r' && header[^1] == '\n'))
            {
                await output.ReadExactlyAsync(one, cancellationToken);
                header.Add(one[0]);
            }
            var text = System.Text.Encoding.ASCII.GetString([.. header]);
            var length = int.Parse(text["Content-Length: ".Length..text.IndexOf('\r')]);
            var body = new byte[length];
            await output.ReadExactlyAsync(body, cancellationToken);
            return JsonDocument.Parse(body).RootElement.Clone();
        }
    }

    /// <summary>
    /// The tool reads the downloaded snapshot: <c>debug</c> prints it, and the replay adapter stops on a breakpoint with the
    /// recorded stack and variables, and refuses to evaluate anything that was not recorded.
    /// </summary>
    private static async Task ReplayAsync(byte[] snapshot, List<JsonElement> events, JsonElement stop)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.dfsnap");
        await File.WriteAllBytesAsync(path, snapshot);
        try
        {
            var summary = new StringWriter();
            Assert.Equal(0, await DotFoundry.Cli.DotFoundryCli.RunAsync(["debug", path], TextReader.Null, summary, TextWriter.Null, interactive: false));
            Assert.True(summary.ToString().Contains("#1 api GET /test"), summary.ToString());
            Assert.Contains("System.InvalidOperationException", summary.ToString());

            var line = stop.GetProperty("line").GetInt32();
            var position = events.FindIndex(e => e.GetProperty("kind").GetString() == "hit" && e.GetProperty("line").GetInt32() == line);
            var expected = Value(events[position], "total");
            var requests = new (string Command, System.Text.Json.Nodes.JsonObject? Arguments)[]
            {
                ("initialize", new() { ["adapterID"] = "dotfoundry" }),
                ("launch", new() { ["snapshot"] = path, ["stopOnEntry"] = false }),
                ("setBreakpoints", new() { ["source"] = new System.Text.Json.Nodes.JsonObject { ["path"] = "/home/me/Probe.Pkg/Code.cs" }, ["breakpoints"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["line"] = line }) }),
                ("configurationDone", null),
                ("stackTrace", new() { ["threadId"] = 1 }),
                ("scopes", new() { ["frameId"] = position * 100 }),
                ("variables", new() { ["variablesReference"] = 1 }),
                ("evaluate", new() { ["expression"] = "total" }),
                ("evaluate", new() { ["expression"] = "System.Environment.Exit(1)" }),
                ("disconnect", null),
            };
            var input = new MemoryStream();
            var seq = 0;
            foreach (var (command, arguments) in requests)
            {
                var request = new System.Text.Json.Nodes.JsonObject { ["seq"] = ++seq, ["type"] = "request", ["command"] = command };
                if (arguments is not null) request["arguments"] = arguments;
                var body = System.Text.Encoding.UTF8.GetBytes(request.ToJsonString());
                input.Write(System.Text.Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
                input.Write(body);
            }
            input.Position = 0;
            var output = new MemoryStream();
            await new DotFoundry.Cli.Debugging.ReplayAdapter(input, output).RunAsync();

            var messages = new List<JsonElement>();
            var text = System.Text.Encoding.UTF8.GetString(output.ToArray());
            for (var at = 0; at < text.Length;)
            {
                var headerEnd = text.IndexOf("\r\n\r\n", at, StringComparison.Ordinal);
                var length = int.Parse(text[(at + "Content-Length: ".Length)..headerEnd]);
                messages.Add(JsonDocument.Parse(text.Substring(headerEnd + 4, length)).RootElement.Clone());
                at = headerEnd + 4 + length;
            }
            JsonElement Response(int requestSeq) => messages.Single(m => m.GetProperty("type").GetString() == "response" && m.GetProperty("request_seq").GetInt32() == requestSeq);

            Assert.All(Enumerable.Range(1, 8), i => Assert.True(Response(i).GetProperty("success").GetBoolean(), Response(i).ToString()));
            var stopped = messages.First(m => m.GetProperty("type").GetString() == "event" && m.GetProperty("event").GetString() == "stopped").GetProperty("body");
            Assert.Equal(("breakpoint", 1), (stopped.GetProperty("reason").GetString(), stopped.GetProperty("threadId").GetInt32()));
            var frame = Response(5).GetProperty("body").GetProperty("stackFrames")[0];
            Assert.Equal(("Probe.Sample.Calculator.Sum", line), (frame.GetProperty("name").GetString(), frame.GetProperty("line").GetInt32()));
            Assert.Contains(Response(7).GetProperty("body").GetProperty("variables").EnumerateArray(), v => v.GetProperty("name").GetString() == "total");
            Assert.Equal(expected, Response(8).GetProperty("body").GetProperty("result").GetString());
            Assert.False(Response(9).GetProperty("success").GetBoolean());
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Installs the probe package; a production environment is instrumented only in debug mode (a sandbox always is).</summary>
    private static async Task InstallProbeAsync(ServiceProvider provider, DotFoundry.Runtime.Environments.EnvironmentRuntime environment, string id, string assembly)
    {
        await using (var install = PlatformServices.Session(provider, environment, PostgresFixture.Company))
        {
            var packages = install.ServiceProvider.GetRequiredService<ExtensionPackageService>();
            var content = TestPackages.Build(id, "1.0.0", (assembly, DynamicAssembly.CompileBytes(id, Prefix + Source, assembly, embedPdb: true)));
            var package = await packages.UploadAsync($"{id}.1.0.0.nupkg", new MemoryStream(content));
            await install.ServiceProvider.GetRequiredService<ExtensionValidationJob>().ValidateAsync(environment.Name, package.SystemId, CancellationToken.None);
            var validated = await install.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContext()
                .Set<ExtensionPackage>().AsNoTracking().SingleAsync(p => p.SystemId == package.SystemId);
            Assert.True(validated.Status == PackageStatus.Valid, validated.Report);
            await packages.InstallAsync(package.SystemId);
        }
        if (!environment.Catalog.Instrumented)
        {
            await provider.GetRequiredService<DebugSessions>().SetDebugModeAsync(environment, true);
        }
        Assert.True(environment.Catalog.Instrumented);
    }

    /// <summary>What an API request does: marks its origin, then runs extension code in an execution.</summary>
    private static async Task RunRequestAsync(ServiceProvider provider, DotFoundry.Runtime.Environments.EnvironmentRuntime environment, SessionRegistry active,
        string requestId, string? header, Action<Type> run, string assembly = "Probe.Pkg")
    {
        await using var scope = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        var origin = scope.ServiceProvider.GetRequiredService<ExecutionOrigin>();
        origin.BeginApi(active, environment, scope.ServiceProvider.GetRequiredService<ICurrentUser>(), requestId, null, header, "GET /test", TimeProvider.System);
        var calculator = environment.Catalog.Assemblies.Single(a => a.GetName().Name == assembly).GetType("Probe.Sample.Calculator")!;
        await using (var unit = await DotFoundry.Runtime.UnitOfWorkScope.BeginAsync(scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>()))
        await using (ExtensionExecution.Begin(unit.Context, scope.ServiceProvider, environment.Services))
            run(calculator);
    }

    private static int MethodId(JsonDocument methods, string name)
        => methods.RootElement.GetProperty("methods").EnumerateArray().FirstOrDefault(m => m.GetProperty("name").GetString() == name) is { ValueKind: JsonValueKind.Object } method
            ? method.GetProperty("id").GetInt32() : -1;

    private static string? Value(JsonElement hit, string name)
        => hit.GetProperty("values").EnumerateArray().First(v => v.GetProperty("n").GetString() == name).GetProperty("v").GetString();

    private static object? Invoke(Assembly assembly, string method, object?[] arguments, Type? generic = null)
    {
        var type = assembly.GetType("Probe.Sample.Calculator")!;
        var found = type.GetMethods(BindingFlags.Public | BindingFlags.Static).First(m => m.Name == method && m.GetParameters().Length == arguments.Length);
        return (generic is null ? found : found.MakeGenericMethod(generic)).Invoke(null, arguments);
    }
}

/// <summary><see cref="DebugProbe.Armed"/> is process-wide: the tests that change it do not run in parallel with each other.</summary>
[CollectionDefinition(Name)]
public sealed class DebugProbeCollection
{
    public const string Name = "Debug probe";
}
