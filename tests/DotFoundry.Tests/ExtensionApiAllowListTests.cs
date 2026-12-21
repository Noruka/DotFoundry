using DotFoundry.Runtime.Extensions;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// The extension API allow-list: what package validation accepts and rejects, the instance additions, unrestricted mode
/// and consent to bundled libraries. Each escape attempt is a small extension that would leave its environment if loaded.
/// </summary>
public class ExtensionApiAllowListTests
{
    // The test packages compile against the assemblies loaded in the process: load the ones the escapes use.
    private static readonly System.Reflection.Assembly[] Loaded =
    [
        typeof(System.IO.Compression.ZipFile).Assembly, typeof(System.Xml.Linq.XDocument).Assembly, typeof(System.Xml.XmlReader).Assembly,
        typeof(System.ComponentModel.TypeDescriptor).Assembly, typeof(System.Security.Cryptography.X509Certificates.X509Store).Assembly,
        typeof(System.Diagnostics.Process).Assembly, typeof(System.Net.Sockets.TcpClient).Assembly, typeof(System.Data.Common.DbProviderFactories).Assembly,
#pragma warning disable SYSLIB0014
        typeof(System.Net.WebRequest).Assembly, typeof(System.Net.HttpWebRequest).Assembly,
#pragma warning restore SYSLIB0014
        typeof(System.Net.Http.HttpClient).Assembly, typeof(System.Text.RegularExpressions.Regex).Assembly, typeof(System.Text.Json.Nodes.JsonNode).Assembly,
        typeof(System.IO.Compression.ZipArchive).Assembly,
    ];

    private const string Table = """
        [Table("thing")] public class Thing : TableEntity { [Key, MaxLength(10), Field("no")] public string No { get; set; } = ""; }
        """;

    private static byte[] Extension(string id, string body, string assembly) => Loaded.Length == 0 ? [] : DynamicAssembly.CompileBytes(id, $$"""
        [assembly: System.Reflection.AssemblyVersion("1.0.0")]
        namespace {{assembly}};
        {{Table}}
        public static class Code { {{body}} }
        """, assembly);

    private static IReadOnlyList<AssemblyFinding> Inspect(string body, ExtensionApiPolicy? policy = null)
    {
        var name = "Api" + Guid.NewGuid().ToString("N")[..8];
        return AssemblyInspector.Inspect(new Dictionary<string, byte[]> { [name] = Extension("t." + name.ToLowerInvariant(), body, name) }, policy: policy);
    }

    public static TheoryData<string, string> Escapes => new()
    {
        { "public static string R() => System.IO.File.ReadAllText(\"/proc/self/environ\");", "System.IO.File" },
        { "public static object R() => System.Net.WebRequest.Create(\"file:///proc/self/environ\");", "System.Net.WebRequest" },
        { "public static void R() => System.IO.Compression.ZipFile.ExtractToDirectory(\"a.zip\", \"/tmp\");", "ZipFile" },
        { "public static object R() => System.Xml.Linq.XDocument.Load(\"/etc/passwd\");", "XDocument.Load" },
        { "public static object R() => System.Xml.XmlReader.Create(\"file:///etc/passwd\");", "XmlReader.Create" },
        { "public static object R() => new System.Threading.Thread(() => { });", "System.Threading.Thread" },
        { "public static object R() => new System.Threading.Timer(_ => { });", "System.Threading.Timer" },
        { "public static object? R() => Type.GetType(\"DotFoundry.Runtime.PlatformOptions, DotFoundry.Runtime\");", "System.Type.GetType" },
        { "public static object? R(object o) => System.ComponentModel.TypeDescriptor.GetProperties(o)[0].GetValue(o);", "PropertyDescriptor.GetValue" },
        { "public static void R() => AppContext.SetSwitch(\"x\", true);", "System.AppContext" },
        { "public static void R() => Console.WriteLine(\"x\");", "System.Console" },
        { "public static string? R() => Environment.GetEnvironmentVariable(\"DOTFOUNDRY_ADMIN_PASSWORD\");", "GetEnvironmentVariable" },
        { "public static object R() => System.Data.Common.DbProviderFactories.GetProviderInvariantNames();", "System.Data.Common" },
        { "public static object R(System.Linq.Expressions.Expression<Func<int>> e) => e.Compile();", "Compile" },
        { "public static object? R(System.Reflection.MethodInfo m) => m.Invoke(null, null);", "Invoke" },
        { "public static object? R(System.Reflection.MethodInfo m, object? a) => System.Reflection.MethodInvoker.Create(m).Invoke(null, a);", "MethodInvoker" },
        { "public static object? R(System.Reflection.ConstructorInfo c, object? a) => System.Reflection.ConstructorInvoker.Create(c).Invoke(a);", "ConstructorInvoker" },
        { "public static object R() => new System.Net.Sockets.TcpClient();", "System.Net.Sockets" },
        { "public static object R() => new System.Net.Http.HttpClient();", "HttpClient" },
        { "public static int R(int[] a) => System.Runtime.InteropServices.MemoryMarshal.Read<int>(System.Runtime.InteropServices.MemoryMarshal.AsBytes(a.AsSpan()));", "MemoryMarshal" },
        { "public static long R(string s) => System.Runtime.CompilerServices.Unsafe.As<string, long>(ref s);", "Unsafe" },
        { "public static object R() => System.Diagnostics.Process.GetCurrentProcess();", "System.Diagnostics.Process" },
        { "public static object R() => new System.Security.Cryptography.X509Certificates.X509Store();", "X509Store" },
    };

    [Theory]
    [MemberData(nameof(Escapes))]
    public void An_api_outside_the_allow_list_is_rejected(string body, string expected)
    {
        var findings = Inspect(body);
        Assert.Contains(findings, f => f.Code == ExtensionSecurityErrors.ForbiddenApi && f.Message.Contains(expected, StringComparison.Ordinal));
        // The extension's own code is never consentable.
        Assert.All(findings, f => Assert.False(f.Consentable));
    }

    [Fact]
    public void Everyday_extension_code_passes()
    {
        var findings = Inspect("""
            public static async System.Threading.Tasks.Task<string> R(string json, string xml)
            {
                var node = System.Text.Json.Nodes.JsonNode.Parse(json)!;
                var doc = System.Xml.Linq.XDocument.Parse(xml);
                var hash = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json)));
                var match = System.Text.RegularExpressions.Regex.IsMatch(json, "^[a-z]+$");
                using var buffer = new System.IO.MemoryStream();
                using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
                using (var writer = new System.IO.StreamWriter(zip.CreateEntry("a.txt").Open()))
                    await writer.WriteAsync(json);
                System.Collections.Generic.List<int> numbers = [1, 2, 3];
                int[] inline = [.. numbers];
                var sum = await System.Threading.Tasks.Task.Run(() => System.Linq.Enumerable.Sum(numbers));
                var name = System.IO.Path.GetFileNameWithoutExtension("report.pdf");
                var thing = Activator.CreateInstance<Thing>();
                var props = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(typeof(Thing).GetProperties(), p => p.Name));
                return $"{node}{doc.Root?.Name}{hash}{match}{buffer.Length}{inline.Length}{sum}{name}{thing.No}{props.Count}{Environment.NewLine}{DateTime.UtcNow:o}{Guid.NewGuid()}";
            }
            """);
        Assert.Empty(findings);
    }

    [Fact]
    public void The_instance_can_add_apis_and_rejects_entries_it_cannot_read()
    {
        Assert.NotEmpty(Inspect("public static void R() => Console.WriteLine(\"x\");"));
        Assert.Empty(Inspect("public static void R() => Console.WriteLine(\"x\");", new ExtensionApiPolicy(["type:System.Console"], unrestricted: false)));
        Assert.Empty(Inspect("public static object R() => System.Xml.Linq.XDocument.Load(\"a.xml\");", new ExtensionApiPolicy(["member:System.Xml.Linq.XDocument.Load"], false)));
        Assert.Equal(["file:System.IO.File", "System.IO"], new ExtensionApiPolicy(["file:System.IO.File", "System.IO", "type:System.Console"], false).InvalidEntries);
    }

    [Fact]
    public void An_unrestricted_instance_warns_but_still_refuses_platform_internals()
    {
        _ = typeof(Npgsql.NpgsqlConnection).Assembly;
        var files = Extension("t.unres", "public static string R() => System.IO.File.ReadAllText(\"a\");", "Unres");
        var unrestricted = new ExtensionValidator(new ExtensionApiPolicy([], unrestricted: true));
        var result = unrestricted.Validate(TestPackages.Build("t.unres", "1.0.0", ("Unres", files)), []);
        Assert.True(result.IsValid, result.Report);
        Assert.Contains("WARN " + ExtensionSecurityErrors.ForbiddenApi, result.Report);

        var npgsql = Extension("t.unresdb", "public static object R() => new Npgsql.NpgsqlConnection();", "UnresDb");
        var refused = unrestricted.Validate(TestPackages.Build("t.unresdb", "1.0.0", ("UnresDb", npgsql)), []);
        Assert.False(refused.IsValid);
        Assert.Contains("platform internals", refused.Report);
    }

    [Fact]
    public async Task A_bundled_library_outside_the_allow_list_waits_for_consent_for_that_version()
    {
        var library = DynamicAssembly.CompileBytes("t.lib", """
            [assembly: System.Reflection.AssemblyVersion("1.0.0")]
            namespace FtpLike;
            public static class Client { public static object Connect() => new System.Net.Sockets.TcpClient(); }
            """, "FtpLike", withExtensionAttribute: false);
        var extension = DynamicAssembly.CompileBytes("t.uses", $$"""
            [assembly: System.Reflection.AssemblyVersion("1.0.0")]
            namespace UsesLib;
            {{Table}}
            public static class Code { public static object R() => FtpLike.Client.Connect(); }
            """, "UsesLib", references: [library]);
        var package = TestPackages.Build("t.uses", "1.0.0", ("UsesLib", extension), ("FtpLike", library));

        var pending = new ExtensionValidator().Validate(package, []);
        Assert.False(pending.IsValid);
        Assert.True(pending.NeedsConsent, pending.Report);
        var flagged = Assert.Single(pending.Libraries);
        Assert.Equal("FtpLike", flagged.Assembly);
        Assert.Equal(AssemblyInspector.Sha256(library), flagged.Sha256);
        Assert.Contains(ExtensionSecurityErrors.LibraryConsentRequired, pending.Report);

        var consented = await new ExtensionValidator().ValidateAsync(package, [], new ExtensionValidationOptions
        {
            ConsentedLibraries = new Dictionary<string, string> { ["FtpLike"] = flagged.Sha256 },
        }, TestContext.Current.CancellationToken);
        Assert.True(consented.IsValid, consented.Report);

        // The consent covers those bytes only: another build of the library asks again.
        var stale = await new ExtensionValidator().ValidateAsync(package, [], new ExtensionValidationOptions
        {
            ConsentedLibraries = new Dictionary<string, string> { ["FtpLike"] = new string('0', 64) },
        }, TestContext.Current.CancellationToken);
        Assert.True(stale.NeedsConsent);
    }

    [Fact]
    public void A_package_whose_own_code_breaks_the_rules_cannot_be_consented()
    {
        var extension = Extension("t.ownbad", "public static string R() => System.IO.File.ReadAllText(\"a\");", "OwnBad");
        var result = new ExtensionValidator().Validate(TestPackages.Build("t.ownbad", "1.0.0", ("OwnBad", extension)), []);
        Assert.False(result.IsValid);
        Assert.False(result.NeedsConsent);
        Assert.Empty(result.Libraries);
    }
}
