using System.IO.Compression;
using System.Net;
using DotFoundry.Cli;
using DotFoundry.Metadata;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// The comparison between two versions of an extension (<see cref="ModelCompatibility"/>, <c>DF0590</c>–<c>DF0597</c>) and
/// <c>dotnet dotfoundry check</c> comparing a build with the previous package.
/// </summary>
public class ModelCompatibilityTests
{
    private const string Id = "t.compat";

    /// <summary>The first version: every kind of object other extensions or clients can use.</summary>
    private const string Original = """
        public sealed class Priority : ExtensibleEnum<Priority>
        {
            public static readonly Priority Low = Value(0);
            public static readonly Priority High = Value(1);
            [Obsoleted(ObsoleteState.Pending)] public static readonly Priority Urgent = Value(2);
        }

        public sealed record TicketClosed(string No, int Minutes) : DotFoundry.Events.IIntegrationEvent;

        public class Ticket : TableEntity
        {
            [Key, MaxLength(20)] public string No { get; set; } = "";
            [MaxLength(50)] public string Title { get; set; } = "";
            public int Minutes { get; set; }
            public string Notes { get; set; } = "";
            [Obsoleted(ObsoleteState.Pending)] public string Legacy { get; set; } = "";
            public Priority Priority { get; set; } = Priority.Low;
        }

        public class TicketCard : CardPage<Ticket>
        {
            protected override void Build(CardBuilder<Ticket> card) => card.Group("General", g => { g.Field(t => t.No); g.Field(t => t.Title); g.Field(t => t.Minutes); });

            [PageAction("Close")] public void Close() { }
        }

        [Page, ApiPage(Publisher = "acme", Group = "support", EntityName = "ticket", EntitySetName = "tickets")]
        public class TicketApi : ApiPage<Ticket>
        {
            protected override void Build(ApiBuilder<Ticket> api) { api.Field(t => t.No); api.Field(t => t.Title); api.Field(t => t.Minutes); }
        }

        public static class TicketRules
        {
            public static int Score(Ticket ticket, int weight) => weight;
        }
        """;

    private static string Version(string version, string code) => $"[assembly: System.Reflection.AssemblyVersion(\"{version}\")]\n{code}";

    private static MetadataModel Model(string version, string code)
        => MetadataCompiler.Compile([DynamicAssembly.Compile(Id, Version(version, code), "T.Compat")]);

    private static IReadOnlyList<CompatibilityIssue> Compare(string changed, string version = "1.1.0")
        => ModelCompatibility.Compare(Model("1.0.0", Original), Model(version, changed), Id);

    [Fact]
    public void The_same_extension_breaks_nothing()
        => Assert.Empty(Compare(Original));

    [Fact]
    public void Additions_and_widenings_break_nothing()
    {
        var changed = Original
            .Replace("public int Minutes { get; set; }", "public long Minutes { get; set; }\n    public decimal Cost { get; set; }")
            .Replace("[MaxLength(50)] public string Title", "[MaxLength(80)] public string Title")
            .Replace("public static readonly Priority High = Value(1);", "public static readonly Priority High = Value(1);\n    public static readonly Priority Critical = Value(3);")
            .Replace("[PageAction(\"Close\")] public void Close() { }", "[PageAction(\"Close\")] public void Close() { }\n    [PageAction(\"Reopen\")] public void Reopen() { }")
            .Replace("api.Field(t => t.Minutes);", "api.Field(t => t.Minutes); api.Field(t => t.Notes);")
            .Replace("public static int Score(Ticket ticket, int weight) => weight;", "public static int Score(Ticket ticket, int weight) => weight;\n    public static int Score(Ticket ticket) => 1;");
        var issues = Compare(changed);
        // Minutes is also published by the API page, whose clients see a wider number type: that is the API's concern.
        Assert.All(issues, i => Assert.Equal(CompatibilityErrors.ApiChanged, i.Code));
        Assert.Single(issues);
    }

    [Fact]
    public void Data_changes_are_DF0590_whatever_the_version()
    {
        var changed = Original
            .Replace("public string Notes { get; set; } = \"\";", "")
            .Replace("[MaxLength(50)] public string Title", "[MaxLength(30)] public string Title")
            .Replace("public Priority Priority { get; set; } = Priority.Low;", "public string Priority { get; set; } = \"\";");
        var issues = Compare(changed, "2.0.0");
        Assert.All(issues.Where(i => i.Object!.StartsWith("t_compat.ticket.", StringComparison.Ordinal)), i => Assert.True(i.Data));
        Assert.Contains(issues, i => i is { Code: CompatibilityErrors.DataChange, Object: "t_compat.ticket.notes" } && i.Message.Contains("[Obsoleted(ObsoleteState.Pending)]"));
        Assert.Contains(issues, i => i is { Code: CompatibilityErrors.DataChange, Object: "t_compat.ticket.title" } && i.Message.Contains("shorter"));
        Assert.Contains(issues, i => i is { Code: CompatibilityErrors.DataChange, Object: "t_compat.ticket.priority" } && i.Message.Contains("type"));
        // The removed property is reported as data, not again as public API.
        Assert.DoesNotContain(issues, i => i.Code == CompatibilityErrors.PublicApiChanged && i.Object!.EndsWith(".Notes", StringComparison.Ordinal));
    }

    [Fact]
    public void A_field_is_removed_after_a_published_pending_version()
    {
        // Legacy was Pending in the previous version: declaring it Removed now is the expected path.
        Assert.Empty(Compare(Original.Replace("[Obsoleted(ObsoleteState.Pending)] public string Legacy", "[Obsoleted(ObsoleteState.Removed)] public string Legacy")));

        // Notes was not: going straight to Removed skips the version that warns the extensions that use it.
        var issue = Assert.Single(Compare(Original.Replace("public string Notes", "[Obsoleted(ObsoleteState.Removed)] public string Notes")));
        Assert.Equal(CompatibilityErrors.DataChange, issue.Code);
        Assert.Contains("did not mark it [Obsoleted(ObsoleteState.Pending)]", issue.Message);
    }

    [Fact]
    public void Removed_contracts_have_their_own_codes()
    {
        var changed = Original
            .Replace("public static readonly Priority High = Value(1);", "")
            .Replace("[Obsoleted(ObsoleteState.Pending)] public static readonly Priority Urgent = Value(2);", "")
            .Replace("public sealed record TicketClosed(string No, int Minutes)", "public sealed record TicketClosed(string No)")
            .Replace("g.Field(t => t.Minutes);", "")
            .Replace("[PageAction(\"Close\")] public void Close() { }", "")
            .Replace("api.Field(t => t.Title);", "")
            .Replace("public static int Score(Ticket ticket, int weight) => weight;", "public static int Score(Ticket ticket, long weight) => 1;");
        var issues = Compare(changed);
        Assert.DoesNotContain(issues, i => i.Data);
        Assert.Contains(issues, i => i is { Code: CompatibilityErrors.EnumValueRemoved, Object: "Priority.High" });
        // A value that was already obsolete may go.
        Assert.DoesNotContain(issues, i => i.Object == "Priority.Urgent");
        Assert.Contains(issues, i => i is { Code: CompatibilityErrors.EventChanged, Object: "TicketClosed.Minutes" });
        Assert.Contains(issues, i => i is { Code: CompatibilityErrors.PageChanged, Object: "TicketCard/Minutes" });
        Assert.Contains(issues, i => i is { Code: CompatibilityErrors.PageChanged, Object: "TicketCard/Close" });
        Assert.Contains(issues, i => i is { Code: CompatibilityErrors.ApiChanged, Object: "acme/support/v1.0/tickets/title" });
        Assert.Contains(issues, i => i is { Code: CompatibilityErrors.PublicApiChanged, Object: "TicketRules.Score" } && i.Message.Contains("Int32"));
        // The event's constructor and Deconstruct change with its property: reported once, as the event.
        Assert.DoesNotContain(issues, i => i.Code == CompatibilityErrors.PublicApiChanged && i.Object!.StartsWith("TicketClosed", StringComparison.Ordinal));
    }

    [Fact]
    public void Removed_objects_are_reported_once()
    {
        var changed = Original[..Original.IndexOf("public class TicketCard", StringComparison.Ordinal)]
            .Replace("public sealed record TicketClosed(string No, int Minutes) : DotFoundry.Events.IIntegrationEvent;", "");
        var issues = Compare(changed);
        Assert.Contains(issues, i => i is { Code: CompatibilityErrors.PageChanged, Object: "TicketCard" });
        Assert.Contains(issues, i => i is { Code: CompatibilityErrors.ApiChanged, Object: "acme/support/v1.0/tickets" });
        Assert.Contains(issues, i => i is { Code: CompatibilityErrors.EventChanged, Object: "TicketClosed" });
        Assert.Contains(issues, i => i is { Code: CompatibilityErrors.PublicApiChanged, Object: "TicketRules" });
        Assert.Equal(4, issues.Count);
    }

    [Theory]
    [InlineData("1.2.0", "1.3.0", false)]
    [InlineData("1.2.0", "1.2.1", false)]
    [InlineData("1.2.0", "2.0.0", true)]
    [InlineData("0.3.1", "0.3.2", false)]
    [InlineData("0.3.1", "0.4.0", true)]
    [InlineData("0.3.1", "1.0.0", true)]
    public void A_new_major_version_announces_breaking_changes(string previous, string next, bool allowed)
    {
        Assert.Equal(allowed, ModelCompatibility.AllowsBreakingChanges(System.Version.Parse(previous), System.Version.Parse(next)));
        Assert.Equal(previous.StartsWith("0.", StringComparison.Ordinal) ? "0.4.0" : "2.0.0", ModelCompatibility.NextBreakingVersion(System.Version.Parse(previous)).ToString(3));
    }

    [Fact]
    public async Task Updating_an_installed_extension_warns_and_names_the_dependents_it_breaks()
    {
        var platform = typeof(DotFoundry.Runtime.Extensions.ExtensionCatalog).Assembly;
        var v1 = DynamicAssembly.CompileBytes(Id, Version("1.0.0", Original), "T.Compat");
        var installed = DynamicAssembly.Load(v1, "T.Compat");
        var validator = new DotFoundry.Runtime.Extensions.ExtensionValidator();

        // Nothing installed uses what goes: valid, with warnings for the extensions and clients elsewhere.
        var update = await validator.ValidateAsync(TestPackages.Build(Id, "1.1.0", ("T.Compat", DynamicAssembly.CompileBytes(Id, Version("1.1.0", WithoutClose), "T.Compat"))), [platform, installed]);
        Assert.True(update.IsValid, update.Report);
        Assert.Contains(update.Messages, m => m.StartsWith($"WARN {CompatibilityErrors.PageChanged} (TicketCard/Close)", StringComparison.Ordinal));
        Assert.Contains(update.Messages, m => m.StartsWith($"WARN {CompatibilityErrors.VersionTooLow}: ", StringComparison.Ordinal));

        // An installed extension places a field after Minutes, which the update takes off the card: invalid, naming it.
        var more = DynamicAssembly.CompileBytes("t.compat.more", """
            [assembly: Extension("t.compat.more", Dependencies = new[] { "t.compat" })]
            [ExtendsPage<TicketCard>] public class TicketCardMore : PageExtension<Ticket>
            {
                protected override void Build(PageExtensionBuilder<Ticket> page) => page.AddAfter("Minutes", c => c.Field(t => t.Notes));
            }
            """, "T.Compat.More", withExtensionAttribute: false, references: [v1]);
        var options = new DotFoundry.Runtime.Extensions.ExtensionValidationOptions
        {
            InstalledPackages = new Dictionary<string, byte[]> { ["t.compat.more"] = TestPackages.Build("t.compat.more", "1.0.0", ("T.Compat.More", more)) },
        };
        var breaking = await validator.ValidateAsync(TestPackages.Build(Id, "2.0.0", ("T.Compat", DynamicAssembly.CompileBytes(Id, Version("2.0.0", Original.Replace("g.Field(t => t.Minutes);", "")), "T.Compat"))),
            [platform, installed, DynamicAssembly.Load(more, "T.Compat.More")], options);
        Assert.False(breaking.IsValid);
        Assert.Contains(breaking.Messages, m => m.StartsWith("ERR The installed extension 't.compat.more' depends on it and would break: DF", StringComparison.Ordinal) && m.Contains("Minutes"));
    }

    // ---- dotnet dotfoundry check --baseline ----

    /// <summary>A build folder with the extension's assembly and a feed folder with the package of version 1.0.0.</summary>
    private sealed class Workspace : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("dotfoundry-compat-").FullName;
        public string Build => Path.Combine(Root, "bin");
        public string Feed => Path.Combine(Root, "feed");
        public string Assembly => Path.Combine(Build, "T.Compat.dll");

        public Workspace(string version, string code)
        {
            Directory.CreateDirectory(Build);
            Directory.CreateDirectory(Feed);
            File.WriteAllBytes(Path.Combine(Feed, $"{Id}.1.0.0.nupkg"), Package(DynamicAssembly.CompileBytes(Id, Version("1.0.0", Original), "T.Compat")));
            File.WriteAllBytes(Assembly, DynamicAssembly.CompileBytes(Id, Version(version, code), "T.Compat"));
        }

        public async Task<(int Code, string Output, string Error)> CheckAsync(params string[] options)
        {
            var output = new StringWriter();
            var error = new StringWriter();
            var code = await DotFoundryCli.RunAsync(["check", Assembly, .. options], TextReader.Null, output, error, interactive: false);
            return (code, output.ToString(), error.ToString());
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static byte[] Package(byte[] assembly)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var entry = zip.CreateEntry("lib/net10.0/T.Compat.dll").Open())
                entry.Write(assembly);
            using var nuspec = new StreamWriter(zip.CreateEntry($"{Id}.nuspec").Open());
            nuspec.Write($"<package><metadata><id>{Id}</id><version>1.0.0</version></metadata></package>");
        }
        return stream.ToArray();
    }

    private static readonly string WithoutClose = Original.Replace("[PageAction(\"Close\")] public void Close() { }", "");

    [Fact]
    public async Task Check_compares_with_the_last_published_version()
    {
        using var minor = new Workspace("1.1.0", WithoutClose);
        var (code, output, error) = await minor.CheckAsync("--source", minor.Feed);
        Assert.Equal(1, code);
        Assert.Contains($"error {CompatibilityErrors.PageChanged} (TicketCard/Close)", error);
        Assert.Contains($"error {CompatibilityErrors.VersionTooLow}: 1 change(s) above break extensions or clients that use version 1.0.0: raise the version to 2.0.0", error);
        Assert.Contains("T.Compat.dll: the model compiles without errors", output);

        using var major = new Workspace("2.0.0", WithoutClose);
        (code, output, error) = await major.CheckAsync("--source", major.Feed);
        Assert.Equal(0, code);
        Assert.Contains($"warning {CompatibilityErrors.PageChanged} (TicketCard/Close)", output);
        Assert.Contains($"compared with {Id} 1.0.0: 1 breaking change(s), announced by the new major version.", output);
        Assert.Empty(error);

        using var same = new Workspace("1.0.1", Original);
        (code, output, _) = await same.CheckAsync("--source", same.Feed);
        Assert.Equal(0, code);
        Assert.Contains($"T.Compat.dll: compared with {Id} 1.0.0: nothing breaks.", output);
    }

    [Fact]
    public async Task Data_changes_fail_the_check_even_with_a_new_major_version()
    {
        using var workspace = new Workspace("2.0.0", Original.Replace("public string Notes { get; set; } = \"\";", ""));
        var (code, _, error) = await workspace.CheckAsync("--baseline", Path.Combine(workspace.Feed, $"{Id}.1.0.0.nupkg"));
        Assert.Equal(1, code);
        Assert.Contains($"error {CompatibilityErrors.DataChange} (t_compat.ticket.notes)", error);
        Assert.DoesNotContain(CompatibilityErrors.VersionTooLow, error);
    }

    [Fact]
    public async Task Check_without_a_previous_version_compares_nothing()
    {
        using var workspace = new Workspace("1.1.0", WithoutClose);
        var (code, output, _) = await workspace.CheckAsync("--no-baseline");
        Assert.Equal(0, code);
        Assert.DoesNotContain("compared with", output);

        // The feed has nothing up to 0.9.0: this is the first version.
        using var first = new Workspace("0.9.0", WithoutClose);
        (code, output, _) = await first.CheckAsync("--source", first.Feed);
        Assert.Equal(0, code);
        Assert.Contains($"{Id} has no published version up to 0.9.0", output);

        // A version that is not there is an error only when it was asked for.
        (code, _, var error) = await workspace.CheckAsync("--baseline", "0.5.0", "--source", workspace.Feed);
        Assert.Equal(1, code);
        Assert.Contains($"error {CompatibilityErrors.BaselineUnavailable}: Version 0.5.0 of {Id} is not in", error);
        (code, _, error) = await workspace.CheckAsync("--baseline", Path.Combine(workspace.Root, "missing.nupkg"));
        Assert.Equal(1, code);
        Assert.Contains(CompatibilityErrors.BaselineUnavailable, error);
        Assert.Equal(2, (await workspace.CheckAsync("--baseline", "1.0.0", "--no-baseline")).Code);
    }

    [Fact]
    public async Task Check_reads_a_NuGet_v3_feed_and_warns_when_it_cannot()
    {
        using var workspace = new Workspace("1.1.0", WithoutClose);
        var package = await File.ReadAllBytesAsync(Path.Combine(workspace.Feed, $"{Id}.1.0.0.nupkg"));
        var feed = new FeedHandler(new Dictionary<string, HttpContent>
        {
            ["/v3/index.json"] = new StringContent("""{"version":"3.0.0","resources":[{"@id":"https://feed.example.com/flat","@type":"PackageBaseAddress/3.0.0"}]}"""),
            [$"/flat/{Id}/index.json"] = new StringContent("""{"versions":["0.9.0","1.0.0","1.1.0-beta.1","3.0.0"]}"""),
            [$"/flat/{Id}/1.0.0/{Id}.1.0.0.nupkg"] = new ByteArrayContent(package),
        });
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(1, await CheckCommand.RunAsync([workspace.Assembly, "--source", "https://feed.example.com/v3/index.json"], output, error, feedHandler: feed));
        Assert.Contains($"error {CompatibilityErrors.PageChanged} (TicketCard/Close)", error.ToString());

        output = new StringWriter();
        Assert.Equal(0, await CheckCommand.RunAsync([workspace.Assembly, "--source", "https://feed.example.com/v3/index.json"], output, new StringWriter(), feedHandler: new FeedHandler(new Dictionary<string, HttpContent>())));
        Assert.Contains($"warning {CompatibilityErrors.BaselineUnavailable}: Could not read https://feed.example.com/v3/index.json", output.ToString());
    }

    private sealed class FeedHandler(Dictionary<string, HttpContent> responses) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responses.TryGetValue(request.RequestUri!.AbsolutePath, out var content)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = content }
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }
}
