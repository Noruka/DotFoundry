using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Platform;
using DotFoundry.Runtime.Telemetry;
using DotFoundry.Tables;
using DotFoundry.Telemetry;
using DotFoundry.Testing;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>What the publisher endpoints receive in the tests: nothing leaves the process.</summary>
public sealed class RecordingPublisher : ITelemetryPublisherSink
{
    public sealed record Sent(Uri Endpoint, IReadOnlyDictionary<string, string> Headers, string EventId, string Message, IReadOnlyDictionary<string, object?> Attributes);

    public ConcurrentQueue<Sent> Events { get; } = new();

    public void Send(Uri endpoint, IReadOnlyDictionary<string, string> headers, TelemetrySeverity severity, string eventId, string message,
        IReadOnlyList<KeyValuePair<string, object?>> attributes)
        => Events.Enqueue(new Sent(endpoint, headers, eventId, message, attributes.ToDictionary(a => a.Key, a => a.Value)));
}

/// <summary>The log records the instance receives, with the attributes of each telemetry event.</summary>
public sealed class CapturedLogs : ILoggerProvider
{
    public sealed record Entry(string Category, string Message, IReadOnlyDictionary<string, object?> Attributes);

    public ConcurrentQueue<Entry> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose() { }

    private sealed class Logger(CapturedLogs owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => owner.Entries.Enqueue(new Entry(category, formatter(state, exception),
                state is IReadOnlyList<KeyValuePair<string, object?>> pairs ? pairs.GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value) : new Dictionary<string, object?>()));
    }
}

/// <summary>An extension compiled in the test that declares a publisher endpoint, sends its own events and fails in several ways.</summary>
public sealed class TelemetryTestEnvironment : DotFoundryTestEnvironment
{
    public const string Endpoint = "https://otlp.example.com/collector/";

    public const string Source = """
        [assembly: Extension("kit.telemetry", Name = "Kit Telemetry", Telemetry = "https://otlp.example.com/collector", TelemetryHeaders = "api-key=k1, x-team=kit")]

        public class SignalNote : TableEntity
        {
            [Key, MaxLength(20)] public string No { get; set; } = "";
            public int Count { get; set; }
        }

        public static class Helper
        {
            public static void Fail() => throw new System.InvalidOperationException("Boom with secret customer data");
        }

        [Page] public class SignalNoteCard : CardPage<SignalNote>
        {
            protected override void Build(CardBuilder<SignalNote> card) => card.Group("General", g => { g.Field(n => n.No); g.Field(n => n.Count); });

            [PageAction("Log")]
            public void Log(SignalNote note, IDataContext data, DotFoundry.Telemetry.ITelemetry<SignalNoteCard> telemetry)
            {
                var count = System.Linq.Enumerable.Count(data.Query<SignalNote>());
                telemetry.LogEvent("KIT-0001", "Note logged", new System.Collections.Generic.Dictionary<string, string>
                {
                    ["note"] = note.No, ["notes"] = count.ToString(), ["long"] = new string('x', 1200),
                }, DotFoundry.Telemetry.TelemetrySeverity.Warning);
            }

            [PageAction("Crash")]
            public void Crash(SignalNote note) => Helper.Fail();

            [PageAction("Bad id")]
            public void BadId(SignalNote note, DotFoundry.Telemetry.ITelemetry<SignalNoteCard> telemetry) => telemetry.LogEvent("DFT9999", "Not mine");
        }

        [DotFoundry.Jobs.Job("signal-ok")]
        public class SignalOk : DotFoundry.Jobs.IJob
        {
            public System.Threading.Tasks.Task RunAsync(DotFoundry.Jobs.JobContext context) => System.Threading.Tasks.Task.CompletedTask;
        }

        [DotFoundry.Jobs.Job("signal-fail")]
        public class SignalFail : DotFoundry.Jobs.IJob
        {
            public System.Threading.Tasks.Task RunAsync(DotFoundry.Jobs.JobContext context) => throw new PlatformException("The job failed for a secret customer (DF0998).");
        }

        public class SignalSubscribers
        {
            [DotFoundry.Events.EventSubscriber<SignalNote>(DotFoundry.Events.TableEvent.OnAfterInsert, Isolated = true)]
            public void AfterInsert(SignalNote note)
            {
                if (note.No.StartsWith("BAD")) throw new PlatformException("The isolated work failed for a secret customer (DF0999).");
            }
        }
        """;

    public static readonly Assembly Assembly = DynamicAssembly.Load(DynamicAssembly.CompileBytes("kit.telemetry", Source, "Kit.Telemetry", withExtensionAttribute: false), "Kit.Telemetry");

    public RecordingPublisher Publisher { get; } = new();

    public CapturedLogs Logs { get; } = new();

    protected override void Configure(DotFoundryTestOptions options)
        => options.AddExtension(Assembly).ConfigurePlatform(services =>
        {
            services.AddSingleton<ITelemetryPublisherSink>(Publisher);
            services.AddSingleton<ILoggerProvider>(Logs);
            // Every action and database command counts as slow, so their signals can be checked.
            services.AddSingleton(new TelemetryOptions { LongRunningAction = TimeSpan.Zero, LongRunningQuery = TimeSpan.Zero });
        });
}

/// <summary>
/// Per-extension telemetry: the endpoint an extension declares (<c>DF0610</c>), its own events and their checks
/// (<c>DF0611</c>, <c>DF0612</c>), the platform's <c>DFT</c> signals attributed to the extension, and the publisher, who
/// receives nothing until staff allow it and then never the user, company or environment in clear, nor error messages.
/// </summary>
public class ExtensionTelemetryTests(TelemetryTestEnvironment env) : IClassFixture<TelemetryTestEnvironment>
{
    private const string Extension = "kit.telemetry";

    [Fact]
    public void An_extension_declares_an_https_endpoint_and_its_headers()
    {
        var endpoint = TelemetryEndpoint.Read("https://otlp.example.com/collector", "api-key=k1, x-team = kit", out var headers, out var error);
        Assert.Null(error);
        Assert.Equal(TelemetryTestEnvironment.Endpoint, endpoint!.ToString());
        Assert.Equal(("k1", "kit"), (headers["api-key"], headers["x-team"]));
        Assert.Equal("https://otlp.example.com/", TelemetryEndpoint.Read("https://otlp.example.com", null, out _, out _)!.ToString());
        Assert.Null(TelemetryEndpoint.Read(null, null, out _, out error));
        Assert.Null(error);

        foreach (var (bad, headerText) in new (string?, string?)[]
        {
            ("http://otlp.example.com", null), ("otlp.example.com", null), ("https://user:pw@otlp.example.com", null),
            ("https://otlp.example.com/?key=1", null), ("https://otlp.example.com", "no-equals"), ("https://otlp.example.com", "a=1,a=2"),
            ("https://otlp.example.com", "bad name=1"), (null, "api-key=k1"),
        })
        {
            Assert.Null(TelemetryEndpoint.Read(bad, headerText, out _, out error));
            Assert.NotNull(error);
        }

        var compiled = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Load(DynamicAssembly.CompileBytes("t.telemetry.bad",
            "[assembly: Extension(\"t.telemetry.bad\", Telemetry = \"http://otlp.example.com\")] public class Nothing { }", "T.Telemetry.Bad", withExtensionAttribute: false),
            "T.Telemetry.Bad")));
        Assert.Equal(MetadataErrorCodes.InvalidTelemetryEndpoint, Assert.Single(compiled.Errors).Code);

        var extension = Assert.Single(MetadataCompiler.Compile(TelemetryTestEnvironment.Assembly).Extensions);
        Assert.Equal(TelemetryTestEnvironment.Endpoint, extension.Telemetry!.ToString());
        Assert.Equal(["api-key", "x-team"], extension.TelemetryHeaders.Keys.Order());
    }

    [Fact]
    public void Event_ids_and_dimensions_are_checked()
    {
        ExtensionTelemetry.Validate("CRM-0001", new Dictionary<string, string> { ["customer.no"] = "C1" });
        ExtensionTelemetry.Validate("crm.posting_done", null);

        foreach (var id in new[] { "", "DFT0001", "dft-mine", "has space", new string('a', 65) })
            Assert.Contains(TelemetryErrors.InvalidEventId, Assert.Throws<ArgumentException>(() => ExtensionTelemetry.Validate(id, null)).Message);
        foreach (var name in new[] { "", "1st", "with space", "dotfoundry.user", new string('a', 65) })
            Assert.Contains(TelemetryErrors.InvalidDimension, Assert.Throws<ArgumentException>(() => ExtensionTelemetry.Validate("CRM-1", new Dictionary<string, string> { [name] = "x" })).Message);
        var many = Enumerable.Range(0, 31).ToDictionary(i => "d" + i, i => "x");
        Assert.Contains(TelemetryErrors.InvalidDimension, Assert.Throws<ArgumentException>(() => ExtensionTelemetry.Validate("CRM-1", many)).Message);
        Assert.Equal("DF0381,DF0012", ExtensionTelemetry.CodesIn("Failed (DF0381) because of DF0012 and DF0381 again; not XDF0001."));
    }

    [Fact]
    public async Task An_extension_event_reaches_the_instance_and_the_publisher_only_once_staff_allow_it()
    {
        env.SkipIfUnavailable();
        await using var session = env.Admin;
        var settings = session.Services.GetRequiredService<ExtensionTelemetrySettings>();
        await settings.SaveAsync(Extension, TelemetryTestEnvironment.Endpoint, false);
        var card = await OpenNoteAsync(session, "T-1");
        env.Publisher.Events.Clear();
        env.Telemetry.Clear();

        // Not allowed yet: the instance and the test see the event, the publisher does not, and the log says why.
        await Invoke(card, "Log");
        var logged = Assert.Single(env.Telemetry.WithId("KIT-0001"));
        Assert.Equal((Extension, "Note logged", TelemetrySeverity.Warning, "T-1"), (logged.ExtensionId, logged.Message, logged.Severity, logged.Dimensions["note"]));
        Assert.Equal(ExtensionTelemetry.MaxExtensionValue, logged.Dimensions["long"].Length);
        var instance = env.Logs.Entries.Last(e => e.Category == ExtensionTelemetry.Category && Equals(e.Attributes.GetValueOrDefault("dotfoundry.event_id"), "KIT-0001"));
        Assert.Equal(("ADMIN", session.Company, env.Runtime.Name, Extension), (instance.Attributes["dotfoundry.user"], instance.Attributes["dotfoundry.company"],
            instance.Attributes["dotfoundry.environment"], instance.Attributes["dotfoundry.extension.id"]));
        Assert.Empty(env.Publisher.Events);
        Assert.Contains(env.Logs.Entries, e => e.Message.Contains(TelemetryErrors.PublisherNotAllowed) && e.Message.Contains(Extension));

        // Allowed: the publisher gets the event with the declared headers, and who and where as keyed hashes.
        var allowed = await settings.SaveAsync(Extension, TelemetryTestEnvironment.Endpoint, true);
        try
        {
            await Invoke(card, "Log");
            var sent = Assert.Single(env.Publisher.Events, e => e.EventId == "KIT-0001");
            Assert.Equal(TelemetryTestEnvironment.Endpoint, sent.Endpoint.ToString());
            Assert.Equal("k1", sent.Headers["api-key"]);
            Assert.Equal(Hash(allowed.HashKey, "ADMIN"), sent.Attributes["dotfoundry.user"]);
            Assert.Equal(Hash(allowed.HashKey, session.Company), sent.Attributes["dotfoundry.company"]);
            Assert.Equal(Hash(allowed.HashKey, env.Runtime.Name), sent.Attributes["dotfoundry.environment"]);
            Assert.Equal(("T-1", "Kit Telemetry"), (sent.Attributes["note"], sent.Attributes["dotfoundry.extension.name"]));

            // An unexpected error: attributed to the extension whose code threw, with its stack lines; the message stays home.
            await Assert.ThrowsAnyAsync<PlatformException>(() => Invoke(card, "Crash"));
            var crash = Assert.Single(env.Telemetry.WithId(TelemetrySignals.UnexpectedError));
            Assert.Equal(Extension, crash.ExtensionId);
            Assert.Contains("at Helper.Fail", crash.Dimensions["stack"]);
            Assert.DoesNotContain("DotFoundry.Runtime", crash.Dimensions["stack"]);
            var crashSent = Assert.Single(env.Publisher.Events, e => e.EventId == TelemetrySignals.UnexpectedError);
            Assert.DoesNotContain(crashSent.Attributes, a => a.Key == "error.message" || (a.Value as string)?.Contains("secret") == true);
            var crashLogged = env.Logs.Entries.Last(e => e.Category == ExtensionTelemetry.Category && Equals(e.Attributes.GetValueOrDefault("dotfoundry.event_id"), TelemetrySignals.UnexpectedError));
            Assert.Equal("Boom with secret customer data", crashLogged.Attributes["error.message"]);

            // The Admin center lists what was sent last.
            var recent = session.Services.GetRequiredService<ExtensionTelemetry>().Recent(Extension, TelemetryTestEnvironment.Endpoint);
            Assert.Equal(TelemetrySignals.LongRunningAction, recent[0].EventId);
            Assert.Contains(recent, r => r.EventId == "KIT-0001" && r.Attributes.Contains("dotfoundry.user=" + Hash(allowed.HashKey, "ADMIN")));
        }
        finally
        {
            await settings.SaveAsync(Extension, TelemetryTestEnvironment.Endpoint, false);
        }

        // Stopped again: nothing more leaves.
        env.Publisher.Events.Clear();
        await Invoke(card, "Log");
        Assert.Empty(env.Publisher.Events);
    }

    [Fact]
    public async Task An_invalid_event_id_fails_the_extension_code()
    {
        env.SkipIfUnavailable();
        await using var session = env.Admin;
        var card = await OpenNoteAsync(session, "T-2");
        // A programming error: the user gets an error id, the log and the test the cause.
        var failed = await Assert.ThrowsAsync<DotFoundry.Runtime.UnexpectedErrorException>(() => Invoke(card, "BadId"));
        var cause = failed.Cause is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : failed.Cause;
        Assert.Contains(TelemetryErrors.InvalidEventId, Assert.IsType<ArgumentException>(cause).Message);
        Assert.Empty(env.Telemetry.WithId("DFT9999"));
    }

    [Fact]
    public async Task Slow_actions_and_database_commands_send_their_signals()
    {
        env.SkipIfUnavailable();
        await using var session = env.Admin;
        var card = await OpenNoteAsync(session, "T-3");
        env.Telemetry.Clear();

        await Invoke(card, "Log");
        var action = Assert.Single(env.Telemetry.WithId(TelemetrySignals.LongRunningAction));
        Assert.Equal((Extension, "SignalNoteCard", "Log", "true"), (action.ExtensionId, action.Dimensions["page"], action.Dimensions["action"], action.Dimensions["succeeded"]));
        Assert.Equal("Signal Note Card · Log", action.Dimensions["operation"]);
        var query = env.Telemetry.WithId(TelemetrySignals.LongRunningQuery).First(q => q.Dimensions["sql"].Contains("signal_note"));
        Assert.Equal((Extension, "Signal Note Card · Log"), (query.ExtensionId, query.Dimensions["operation"]));
    }

    [Fact]
    public async Task Jobs_and_isolated_subscribers_send_their_outcome()
    {
        env.SkipIfUnavailable();
        await using var session = env.Admin;
        env.Telemetry.Clear();

        await RunJobAsync(session, "SignalOk");
        var finished = Assert.Single(env.Telemetry.WithId(TelemetrySignals.JobFinished));
        Assert.Equal(Extension, finished.ExtensionId);
        Assert.EndsWith("signal-ok", finished.Dimensions["job"]);

        await Assert.ThrowsAnyAsync<Exception>(() => RunJobAsync(session, "SignalFail"));
        var failed = Assert.Single(env.Telemetry.WithId(TelemetrySignals.JobFailed));
        Assert.Equal((Extension, TelemetrySeverity.Error, "DF0998"), (failed.ExtensionId, failed.Severity, failed.Dimensions["codes"]));
        Assert.Contains("at SignalFail.RunAsync", failed.Dimensions["stack"]);
        Assert.DoesNotContain(failed.Dimensions.Values, v => v.Contains("secret"));

        await OpenNoteAsync(session, "BAD-1");
        var isolated = Assert.Single(env.Telemetry.WithId(TelemetrySignals.IsolatedSubscriberFailed));
        Assert.Equal((Extension, "SignalSubscribers.AfterInsert", "DF0999"), (isolated.ExtensionId, isolated.Dimensions["subscriber"], isolated.Dimensions["codes"]));
        Assert.DoesNotContain(isolated.Dimensions.Values, v => v.Contains("secret"));
    }

    [Fact]
    public async Task Staff_see_the_declared_endpoints_and_allow_them_in_the_admin_center()
    {
        env.SkipIfUnavailable();
        await using var session = env.Admin;
        var source = session.Services.GetRequiredService<TableSource<PlatformExtensionTelemetry>>();
        var row = Assert.Single(await source.ReadAsync(TableSourceQuery.All, CancellationToken.None), r => r.ExtensionId == Extension);
        Assert.Equal((TelemetryTestEnvironment.Endpoint, "Kit Telemetry", "api-key, x-team"), (row.Endpoint, row.ExtensionName, row.Headers));
        Assert.Contains(env.Runtime.Name, row.Environments);

        row.SendToPublisher = true;
        try
        {
            Assert.True((await source.ModifyAsync(row, CancellationToken.None)).SendToPublisher);
            Assert.NotNull(session.Services.GetRequiredService<ExtensionTelemetrySettings>().Allowed(Extension, new Uri(TelemetryTestEnvironment.Endpoint)));
        }
        finally
        {
            row.SendToPublisher = false;
            Assert.False((await source.ModifyAsync(row, CancellationToken.None)).SendToPublisher);
        }
        Assert.Null(session.Services.GetRequiredService<ExtensionTelemetrySettings>().Allowed(Extension, new Uri(TelemetryTestEnvironment.Endpoint)));
    }

    private static string Hash(Guid key, string value)
        => Convert.ToHexString(HMACSHA256.HashData(key.ToByteArray(), Encoding.UTF8.GetBytes(value)))[..16].ToLowerInvariant();

    private static async Task<dynamic> OpenNoteAsync(TestSession session, string no)
    {
        var type = TelemetryTestEnvironment.Assembly.GetType("SignalNote")!;
        var note = (TableEntity)Activator.CreateInstance(type)!;
        type.GetProperty("No")!.SetValue(note, no);
        var table = session.Environment.Model.FindTable(type)!;
        var saved = (TableEntity)(await session.Services.GetRequiredService<DotFoundry.Runtime.TableService>().SaveAsync(table, note, null)).Entity;
        var method = typeof(TestSession).GetMethods().Single(m => m.Name == nameof(TestSession.OpenCardAsync) && m.IsGenericMethodDefinition
            && m.GetParameters() is [{ ParameterType: var first }, _] && first == typeof(Guid));
        var task = (Task)method.MakeGenericMethod(TelemetryTestEnvironment.Assembly.GetType("SignalNoteCard")!).Invoke(session, [saved.SystemId, CancellationToken.None])!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    private static Task RunJobAsync(TestSession session, string job)
        => (Task)typeof(TestSession).GetMethod(nameof(TestSession.RunJobAsync))!.MakeGenericMethod(TelemetryTestEnvironment.Assembly.GetType(job)!)
            .Invoke(session, [null, CancellationToken.None])!;

    private static Task<TestActionResult> Invoke(dynamic card, string action) => (Task<TestActionResult>)card.InvokeAsync(action, null, null, CancellationToken.None);
}
