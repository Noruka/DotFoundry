using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Cli;
using DotFoundry.ControlPlane;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensions.Development;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Publishing from the developer's machine: developer tokens (only for sandboxes, hashed, expiring, bound to one
/// environment, obtained through the browser sign-in), <c>dotnet dotfoundry publish</c> against a fake instance, the session file VS Code attaches with, and
/// the project files the wizard writes for it.
/// </summary>
public class DeveloperPublishTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly string RepositoryTemplate = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "templates", "DotFoundry.Extension"));

    [Fact]
    public async Task A_token_works_only_for_its_sandbox_until_it_expires_or_is_deleted()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 19, 9, 0, 0, TimeSpan.Zero));
        await using var provider = PlatformServices.Build(pg, clock, services => services.AddSingleton<DeveloperTokens>());
        var registry = await PlatformServices.StartAsync(provider);
        await using (var control = PlatformServices.Session(provider, registry.ControlPlane, company: null))
            await control.ServiceProvider.GetRequiredService<ControlPlaneService>().RequestCreateAsync("default", "dev-sandbox", EnvironmentType.Sandbox, "Main");
        await provider.GetRequiredService<EnvironmentProvisioner>().CreateAsync("dev-sandbox", "Main");
        var production = registry.Default;
        var tokens = provider.GetRequiredService<DeveloperTokens>();
        var owner = Guid.NewGuid();

        var refused = await Assert.ThrowsAsync<DotFoundry.Tables.PlatformException>(() => tokens.CreateAsync(owner, "Dev", production.Name, null, TimeSpan.FromHours(8)));
        Assert.Contains(DeveloperPublishErrors.NotSandbox, refused.Message);

        var (row, token) = await tokens.CreateAsync(owner, "Dev", "dev-sandbox", "Laptop", TimeSpan.FromHours(8), PublicKey);
        Assert.StartsWith(DeveloperTokens.Prefix, token);
        Assert.Equal(DeveloperTokens.Hash(token), row.TokenHash);
        Assert.StartsWith(row.Prefix, token);
        var stored = Assert.Single(await tokens.ListAsync());
        Assert.DoesNotContain(token, stored.TokenHash);

        var identity = await tokens.ValidateAsync(token, "default", "dev-sandbox");
        Assert.Equal((row.SystemId, owner, "default", "dev-sandbox"), (identity!.TokenId, identity.UserId, identity.CustomerCode, identity.Environment));
        Assert.Equal(clock.GetUtcNow(), Assert.Single(await tokens.ListAsync()).LastUsedAt);
        Assert.Null(await tokens.ValidateAsync(token, "default", production.Name));
        Assert.Null(await tokens.ValidateAsync(token, "other", "dev-sandbox"));
        Assert.Null(await tokens.ValidateAsync(token + "x", "default", "dev-sandbox"));
        Assert.Null(await tokens.ValidateAsync("not-a-token", "default", "dev-sandbox"));

        Assert.Equal(PublicKey, identity.PublicKey);
        Assert.Equal(clock.GetUtcNow().AddHours(8), row.ExpiresAt);
        clock.Advance(TimeSpan.FromHours(9));
        Assert.Null(await tokens.ValidateAsync(token, "default", "dev-sandbox"));

        var (second, again) = await tokens.CreateAsync(owner, "Dev", "dev-sandbox", null, TimeSpan.FromDays(365), PublicKey);
        Assert.Equal(clock.GetUtcNow().AddHours(DeveloperTokens.MaxHours), second.ExpiresAt);
        Assert.NotNull(await tokens.ValidateAsync(again, "default", "dev-sandbox"));
        await tokens.DeleteAsync(second.SystemId);
        Assert.Null(await tokens.ValidateAsync(again, "default", "dev-sandbox"));

        // The browser sign-in: a one-time code for a loopback address, redeemed once with the PKCE verifier.
        const string verifier = "a-verifier-long-enough-for-pkce-0123456789abcdef";
        var challenge = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Throws<DotFoundry.Tables.PlatformException>(() => tokens.Authorize(owner, "Dev", "dev-sandbox", "https://evil.example.com/", challenge));
        Assert.Throws<DotFoundry.Tables.PlatformException>(() => tokens.Authorize(owner, "Dev", production.Name, "http://127.0.0.1:5000/", challenge));
        var code = tokens.Authorize(owner, "Dev", "dev-sandbox", "http://127.0.0.1:5000/", challenge);
        Assert.Null(await tokens.RedeemAsync(code, "wrong-verifier", "http://127.0.0.1:5000/", "dev-sandbox", null, PublicKey));
        code = tokens.Authorize(owner, "Dev", "dev-sandbox", "http://127.0.0.1:5000/", challenge);
        Assert.Null(await tokens.RedeemAsync(code, verifier, "http://127.0.0.1:5001/", "dev-sandbox", null, PublicKey));
        code = tokens.Authorize(owner, "Dev", "dev-sandbox", "http://127.0.0.1:5000/", challenge);
        clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Null(await tokens.RedeemAsync(code, verifier, "http://127.0.0.1:5000/", "dev-sandbox", null, PublicKey));
        // Without a public key there is no token: every request must be signed by the computer that asked for it.
        code = tokens.Authorize(owner, "Dev", "dev-sandbox", "http://127.0.0.1:5000/", challenge);
        Assert.Null(await tokens.RedeemAsync(code, verifier, "http://127.0.0.1:5000/", "dev-sandbox", null, null));
        code = tokens.Authorize(owner, "Dev", "dev-sandbox", "http://127.0.0.1:5000/", challenge);
        Assert.Null(await tokens.RedeemAsync(code, verifier, "http://127.0.0.1:5000/", "dev-sandbox", null, "bm90LWEta2V5"));
        code = tokens.Authorize(owner, "Dev", "dev-sandbox", "http://127.0.0.1:5000/", challenge);
        var (_, signedIn) = (await tokens.RedeemAsync(code, verifier, "http://127.0.0.1:5000/", "dev-sandbox", "dotnet dotfoundry on laptop", PublicKey))!.Value;
        Assert.Equal(owner, (await tokens.ValidateAsync(signedIn, "default", "dev-sandbox"))!.UserId);
        Assert.Null(await tokens.RedeemAsync(code, verifier, "http://127.0.0.1:5000/", "dev-sandbox", null, PublicKey));
        await tokens.DeleteWhereAsync(t => t.Description == "dotnet dotfoundry on laptop");

        // Deleting the environment deletes its tokens: a new sandbox with the same name does not inherit them.
        await tokens.CreateAsync(owner, "Dev", "dev-sandbox", null, TimeSpan.FromHours(1), PublicKey);
        Assert.Equal(2, (await tokens.ListAsync()).Count);
        await new DeveloperTokenLifecycle(tokens).EnvironmentDeletedAsync("dev-sandbox");
        Assert.Empty(await tokens.ListAsync());
    }

    private static readonly System.Security.Cryptography.ECDsa Key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
    private static readonly string PublicKey = Convert.ToBase64String(Key.ExportSubjectPublicKeyInfo());

    [Fact]
    public void A_request_proves_it_comes_from_the_computer_the_token_was_issued_to()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var proofs = new DeveloperProof(clock);
        var header = PublishCommand.ProofSigner.Proof(Key, "POST", "/default/sandbox/_dev/packages?file=a.nupkg", clock.GetUtcNow());

        Assert.True(proofs.Verify(header, PublicKey, "POST", "/default/sandbox/_dev/packages?file=a.nupkg", out var reason), reason);
        Assert.False(proofs.Verify(header, PublicKey, "POST", "/default/sandbox/_dev/packages?file=a.nupkg", out reason));
        Assert.Contains("already used", reason);

        var fresh = PublishCommand.ProofSigner.Proof(Key, "POST", "/default/sandbox/_dev/packages?file=a.nupkg", clock.GetUtcNow());
        Assert.False(proofs.Verify(fresh, PublicKey, "POST", "/default/sandbox/_dev/packages?file=b.nupkg", out _));
        Assert.False(proofs.Verify(fresh, PublicKey, "GET", "/default/sandbox/_dev/packages?file=a.nupkg", out _));
        using var other = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        Assert.False(proofs.Verify(fresh, Convert.ToBase64String(other.ExportSubjectPublicKeyInfo()), "POST", "/default/sandbox/_dev/packages?file=a.nupkg", out _));
        Assert.False(proofs.Verify(fresh, null, "POST", "/default/sandbox/_dev/packages?file=a.nupkg", out reason));
        Assert.Contains("without a key", reason);
        Assert.False(proofs.Verify(null, PublicKey, "POST", "/default/sandbox/_dev/packages?file=a.nupkg", out _));
        Assert.False(proofs.Verify("t=1;n=short;s=AAAA", PublicKey, "POST", "/", out _));

        var old = PublishCommand.ProofSigner.Proof(Key, "GET", "/x", clock.GetUtcNow() - TimeSpan.FromMinutes(6));
        Assert.False(proofs.Verify(old, PublicKey, "GET", "/x", out reason));
        Assert.Contains("clock", reason);
        Assert.True(DeveloperProof.IsPublicKey(PublicKey));
        Assert.False(DeveloperProof.IsPublicKey("bm90LWEta2V5"));
    }

    [Fact]
    public async Task Publishing_needs_a_sandbox_in_its_own_container_when_the_instance_starts_them()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, TimeProvider.System, services => services.AddSingleton(new DeveloperPublishOptions { RequireIsolatedSandbox = true }).AddSingleton<DeveloperTokens>());
        var registry = await PlatformServices.StartAsync(provider);
        var tokens = provider.GetRequiredService<DeveloperTokens>();
        var refused = Assert.Throws<DotFoundry.Tables.PlatformException>(() => tokens.RequireIsolation(registry.Default));
        Assert.Contains(DotFoundry.Runtime.Security.SecurityHardeningErrors.SandboxNotIsolated, refused.Message);
        tokens.RequireIsolation(new RemoteEnvironment("box", "default", EnvironmentType.Sandbox, "box", EnvironmentHosting.Container, null, false));
    }

    [Fact]
    public void The_target_comes_from_dotfoundry_json_and_the_options()
    {
        var project = Directory.CreateTempSubdirectory("dotfoundry-publish-").FullName;
        try
        {
            Assert.Contains(CliErrors.PublishFailed, Assert.Throws<CliException>(() => PublishCommand.ResolveTarget(project, null, null, null)).Code);
            File.WriteAllText(Path.Combine(project, PublishCommand.ConfigFile), """
                {
                  // comments are allowed
                  "defaultTarget": "local",
                  "targets": {
                    "local": { "url": "https://localhost:7501/", "environment": "default/sandbox" },
                    "shared": { "url": "https://erp.example.com/base", "environment": "/acme/test/" },
                  }
                }
                """);
            var local = PublishCommand.ResolveTarget(project, null, null, null);
            Assert.Equal(("local", "default", "sandbox"), (local.Name, local.Tenant, local.Environment));
            Assert.Equal("https://localhost:7501/default/sandbox/_dev/packages", local.At("_dev/packages").ToString());
            var shared = PublishCommand.ResolveTarget(project, "shared", null, null);
            Assert.Equal("https://erp.example.com/base/acme/test/_dev/debug", shared.At("_dev/debug").ToString());
            Assert.Equal("https://erp.example.com/acme/test", shared.Key);
            var overridden = PublishCommand.ResolveTarget(project, "local", "http://localhost:5501", "contoso/dev");
            Assert.Equal("http://localhost:5501/contoso/dev/", overridden.At("").ToString());
            Assert.Equal(CliErrors.PublishFailed, Assert.Throws<CliException>(() => PublishCommand.ResolveTarget(project, "missing", null, null)).Code);
            Assert.Equal(CliErrors.PublishFailed, Assert.Throws<CliException>(() => PublishCommand.ResolveTarget(project, null, null, "sandbox")).Code);
            Assert.Equal(CliErrors.PublishFailed, Assert.Throws<CliException>(() => PublishCommand.ResolveTarget(project, null, "ftp://x", null)).Code);
        }
        finally { Directory.Delete(project, true); }
    }

    [Fact]
    public async Task Publish_packs_uploads_waits_for_the_install_and_opens_a_live_session()
    {
        var root = Directory.CreateTempSubdirectory("dotfoundry-publish-").FullName;
        try
        {
            var project = Directory.CreateDirectory(Path.Combine(root, "Contoso.Sales")).FullName;
            var home = Path.Combine(root, "home");
            File.WriteAllText(Path.Combine(project, "Contoso.Sales.csproj"), "<Project />");
            File.WriteAllText(Path.Combine(project, PublishCommand.ConfigFile), """{ "targets": { "local": { "url": "https://localhost:7501", "environment": "default/sandbox" } } }""");
            var server = new FakeInstance("Installed");
            var opened = new List<string>();
            var checkedAssembly = "";
            var host = Host(home, server, url => opened.Add(Browse(url)), check: path => checkedAssembly = path);
            var stdout = new StringWriter();
            var stderr = new StringWriter();

            var code = await PublishCommand.RunAsync(["--project", project, "--debug"], stdout, stderr, host);

            Assert.True(code == 0, stderr.ToString() + stdout);
            Assert.Equal(Path.Combine(project, "bin", "Debug", "net10.0", "Contoso.Sales.dll"), checkedAssembly);
            Assert.StartsWith("https://localhost:7501/account/developer-authorize?environment=default%2Fsandbox&redirect_uri=http%3A%2F%2F127.0.0.1%3A", opened[0]);
            Assert.Equal(["POST /default/sandbox/_dev/token", "POST /default/sandbox/_dev/packages?file=contoso.sales.1.0.0.nupkg", "GET /default/sandbox/_dev/packages/" + FakeInstance.Package,
                "GET /default/sandbox/_dev/packages/" + FakeInstance.Package, "POST /default/sandbox/_dev/debug"], server.Requests);
            Assert.Equal("the-code", server.Exchanged?["code"]?.GetValue<string>());
            Assert.Equal(43, server.Exchanged?["codeVerifier"]?.GetValue<string>().Length);
            Assert.All(server.Tokens.Skip(1), t => Assert.Equal("dfdev_secret", t));
            Assert.True(DeveloperProof.IsPublicKey(server.Exchanged?["publicKey"]?.GetValue<string>()));
            Assert.Empty(server.Unproven);
            Assert.Equal(FakeInstance.PackageBytes, server.Uploaded);
            Assert.Contains("contoso.sales 1.0.0: Installed", stdout.ToString());
            Assert.Contains("  WARN No symbols", stdout.ToString());
            Assert.Equal("https://localhost:7501/default/sandbox/", opened[1]);
            var session = JsonNode.Parse(File.ReadAllText(Path.Combine(project, PublishCommand.SessionFile)))!;
            Assert.Equal(("https://localhost:7501", "default/sandbox", FakeInstance.Session.ToString(), "debug-token"),
                (session["address"]!.GetValue<string>(), session["environment"]!.GetValue<string>(), session["session"]!.GetValue<string>(), session["token"]!.GetValue<string>()));

            // The token was saved with its key for the sandbox: the next publish does not sign in again.
            var issuedKey = server.Exchanged?["publicKey"]?.GetValue<string>();
            server = new FakeInstance("Installed") { ExpectedKey = issuedKey };
            Assert.Equal(0, await PublishCommand.RunAsync(["--project", project], TextWriter.Null, TextWriter.Null, Host(home, server, _ => throw new InvalidOperationException("no browser"))));
            Assert.All(server.Tokens, t => Assert.Equal("dfdev_secret", t));
            Assert.DoesNotContain(server.Requests, r => r.EndsWith("/_dev/debug") || r.EndsWith("/_dev/token"));
            Assert.Empty(server.Unproven);
            Assert.Contains("dfdev_secret", File.ReadAllText(Path.Combine(home, "tokens.json")));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(home, "tokens.json")));

            // A revoked token: the sandbox answers 401, the command signs in again once and publishes.
            server = new FakeInstance("Installed") { RefuseToken = "dfdev_secret", IssuedToken = "dfdev_renewed" };
            Assert.Equal(0, await PublishCommand.RunAsync(["--project", project], TextWriter.Null, TextWriter.Null, Host(home, server, url => Browse(url))));
            Assert.Contains("POST /default/sandbox/_dev/token", server.Requests);
            Assert.Contains("dfdev_renewed", File.ReadAllText(Path.Combine(home, "tokens.json")));

            // Signing out revokes the token on the instance and forgets it.
            server = new FakeInstance("Installed");
            Assert.Equal(0, await PublishCommand.RunAsync(["--project", project, "--sign-out"], TextWriter.Null, TextWriter.Null, Host(home, server, _ => { })));
            Assert.Equal(["DELETE /default/sandbox/_dev/token"], server.Requests);
            Assert.DoesNotContain("dfdev_renewed", File.ReadAllText(Path.Combine(home, "tokens.json")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Publish_fails_with_the_report_when_the_sandbox_does_not_install_the_package()
    {
        var root = Directory.CreateTempSubdirectory("dotfoundry-publish-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "Contoso.Sales.csproj"), "<Project />");
            var stderr = new StringWriter();
            var cancelled = await Assert.ThrowsAsync<CliException>(() => PublishCommand.RunAsync(["--project", root, "--url", "https://localhost:7501", "--environment", "default/sandbox"],
                TextWriter.Null, stderr, Host(Path.Combine(root, "home"), new FakeInstance("Invalid"), url => Browse(url, refuse: true))));
            Assert.Equal(CliErrors.PublishFailed, cancelled.Code);
            Assert.Contains("access_denied", cancelled.Message);

            // The check fails: nothing reaches the instance.
            var server = new FakeInstance("Installed");
            var checkFailed = await Assert.ThrowsAsync<CliException>(() => PublishCommand.RunAsync(["--project", root, "--url", "https://localhost:7501", "--environment", "default/sandbox"],
                TextWriter.Null, stderr, Host(Path.Combine(root, "home"), server, _ => { }, token: "dfdev_secret", check: _ => throw new CliException(CliErrors.PackageRejected, "check failed"))));
            Assert.Equal(CliErrors.PackageRejected, checkFailed.Code);
            Assert.Empty(server.Requests);

            var rejected = await Assert.ThrowsAsync<CliException>(() => PublishCommand.RunAsync(["--project", root, "--url", "https://localhost:7501", "--environment", "default/sandbox"],
                TextWriter.Null, stderr, Host(Path.Combine(root, "home"), new FakeInstance("Invalid"), _ => { }, token: "dfdev_secret")));
            Assert.Equal(CliErrors.PackageRejected, rejected.Code);
            Assert.Contains("  ERR DF0001", stderr.ToString());

            var unauthorized = await Assert.ThrowsAsync<TokenRejectedException>(() => PublishCommand.RunAsync(["--project", root, "--url", "https://localhost:7501", "--environment", "default/sandbox"],
                TextWriter.Null, TextWriter.Null, Host(Path.Combine(root, "home"), new FakeInstance("Installed") { RefuseToken = "dfdev_secret" }, _ => { }, token: "dfdev_secret")));
            Assert.Equal(CliErrors.PublishFailed, unauthorized.Code);
            Assert.Contains(DeveloperPublishErrors.TokenRejected, unauthorized.Message);

            var failedPack = await Assert.ThrowsAsync<CliException>(() => PublishCommand.RunAsync(["--project", root, "--url", "https://localhost:7501", "--environment", "default/sandbox"],
                TextWriter.Null, stderr, new PublishCommand.Host
                {
                    Home = Path.Combine(root, "home"), Environment = name => name == PublishCommand.TokenVariable ? "dfdev_secret" : null,
                    Pack = (_, _, _) => Task.FromResult((1, "error CS1002: ; expected")),
                }));
            Assert.Equal(CliErrors.PublishFailed, failedPack.Code);
            Assert.Contains("CS1002", stderr.ToString());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task New_writes_the_publish_target_and_the_VS_Code_files()
    {
        var root = Directory.CreateTempSubdirectory("dotfoundry-cli-").FullName;
        try
        {
            var output = Path.Combine(root, "Contoso.Sales");
            var stderr = new StringWriter();
            var code = await DotFoundryCli.RunAsync(["new", "Contoso.Sales", "--no-tests", "-o", output, "--template", RepositoryTemplate, "--dev-environment", "contoso/dev"],
                TextReader.Null, TextWriter.Null, stderr, interactive: false);
            Assert.True(code == 0, stderr.ToString());

            var target = PublishCommand.ResolveTarget(output, null, null, null);
            Assert.Equal(("local", "https://localhost:7501/", "contoso", "dev"), (target.Name, target.Url.ToString(), target.Tenant, target.Environment));
            var launch = JsonNode.Parse(File.ReadAllText(Path.Combine(output, ".vscode", "launch.json")))!["configurations"]![0]!;
            Assert.Equal(("dotfoundry", "attach", "dotfoundry: publish and debug"), (launch["type"]!.GetValue<string>(), launch["request"]!.GetValue<string>(), launch["preLaunchTask"]!.GetValue<string>()));
            Assert.EndsWith("obj/dotfoundry/debug-session.json", launch["sessionFile"]!.GetValue<string>());
            var tasks = JsonNode.Parse(File.ReadAllText(Path.Combine(output, ".vscode", "tasks.json")))!["tasks"]!.AsArray();
            Assert.Equal(["dotfoundry: publish", "dotfoundry: publish and debug"], tasks.Select(t => t!["label"]!.GetValue<string>()));
            var profile = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "Properties", "launchSettings.json")))!["profiles"]!["DotFoundry: publish"]!;
            Assert.Equal(("Executable", "dotnet", "dotfoundry publish --open"),
                (profile["commandName"]!.GetValue<string>(), profile["executablePath"]!.GetValue<string>(), profile["commandLineArgs"]!.GetValue<string>()));

            Assert.Equal(CliErrors.InvalidTarget, (await RunNewAsync(root, "--dev-url", "localhost")).Code);
            Assert.Equal(CliErrors.InvalidTarget, (await RunNewAsync(root, "--dev-environment", "sandbox")).Code);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task The_debugger_attaches_with_the_session_file_of_publish()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, $$"""{ "address": "https://erp.example.com", "environment": "default/sandbox", "session": "{{FakeInstance.Session}}", "token": "debug-token" }""");
            (Uri Address, string Token)? connected = null;
            var toAdapter = new System.IO.Pipelines.Pipe();
            var fromAdapter = new System.IO.Pipelines.Pipe();
            var adapter = new DotFoundry.Cli.Debugging.ReplayAdapter(toAdapter.Reader.AsStream(), fromAdapter.Writer.AsStream())
            {
                Connect = (address, token, _) =>
                {
                    connected = (address, token);
                    throw new InvalidOperationException("no server in this test");
                },
            };
            var running = adapter.RunAsync();
            var dap = new DebuggingTests.DapClient(toAdapter.Writer.AsStream(), fromAdapter.Reader.AsStream());
            await dap.RequestAsync("initialize", new() { ["adapterID"] = "dotfoundry" });
            await dap.RequestAsync("attach", new() { ["sessionFile"] = file });
            Assert.Equal(($"wss://erp.example.com/default/sandbox/_debug/{FakeInstance.Session}", "debug-token"), (connected!.Value.Address.ToString(), connected.Value.Token));

            var missing = await dap.RequestAsync("attach", new() { ["sessionFile"] = file + ".missing" });
            Assert.False(missing.GetProperty("success").GetBoolean());
            Assert.Contains("publish --debug", missing.GetProperty("message").GetString());
            toAdapter.Writer.Complete();
        }
        finally { File.Delete(file); }
    }

    private static async Task<CliException> RunNewAsync(string root, params string[] options)
    {
        var stderr = new StringWriter();
        var code = await DotFoundryCli.RunAsync(["new", "Fabrikam.Fleet", "-o", Path.Combine(root, Guid.NewGuid().ToString("N")), "--template", RepositoryTemplate, .. options],
            TextReader.Null, TextWriter.Null, stderr, interactive: false);
        Assert.Equal(1, code);
        var text = stderr.ToString();
        return new CliException(text.Split(':')[0].Replace("error ", "").Trim(), text);
    }

    private static PublishCommand.Host Host(string home, FakeInstance server, Action<string> open, string? token = null, Action<string>? check = null) => new()
    {
        Home = home,
        Handler = server,
        Environment = name => name switch
        {
            PublishCommand.TokenVariable => token,
            PublishCommand.KeyVariable when token is not null => Convert.ToBase64String(Key.ExportPkcs8PrivateKey()),
            _ => null,
        },
        Pack = (csproj, folder, _) =>
        {
            var built = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(csproj)!, "bin", "Debug", "net10.0")).FullName;
            File.WriteAllText(Path.Combine(built, "Contoso.Sales.dll"), "assembly");
            File.WriteAllBytes(Path.Combine(folder, "contoso.sales.1.0.0.nupkg"), FakeInstance.PackageBytes);
            return Task.FromResult((0, ""));
        },
        Check = (path, _, _) =>
        {
            check?.Invoke(path);
            return 0;
        },
        OpenBrowser = open,
        PollInterval = TimeSpan.Zero,
        SignInTimeout = TimeSpan.FromSeconds(20),
    };

    /// <summary>What the browser does after the developer signs in and answers: back to the command line's loopback address.</summary>
    private static string Browse(string address, bool refuse = false)
    {
        if (!address.Contains(DeveloperTokens.AuthorizePath, StringComparison.Ordinal))
            return address;
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(address).Query);
        var redirect = query["redirect_uri"]!;
        Assert.True(DeveloperTokens.IsLoopback(redirect), redirect);
        var answer = refuse ? "error=access_denied" : "code=the-code";
        _ = Task.Run(async () =>
        {
            using var browser = new HttpClient();
            await browser.GetAsync($"{redirect}favicon.ico");
            await browser.GetAsync($"{redirect}?{answer}&state={query["state"]}");
        });
        return address;
    }

    /// <summary>The publish endpoints of a sandbox: the package goes Validating, then <c>final</c>.</summary>
    private sealed class FakeInstance(string final) : HttpMessageHandler
    {
        public static readonly Guid Package = new("00000000-0000-0000-0000-0000000000a1");
        public static readonly Guid Session = new("00000000-0000-0000-0000-0000000000b2");

        public static readonly byte[] PackageBytes = Zip(("lib/net10.0/Contoso.Sales.dll", "assembly"), ("contoso.sales.nuspec", "<package />"));

        public List<string> Requests { get; } = [];
        public List<string?> Tokens { get; } = [];

        /// <summary>Requests with a token whose proof was missing or wrong.</summary>
        public List<string> Unproven { get; } = [];

        private readonly DeveloperProof _proofs = new(TimeProvider.System);
        /// <summary>The key requests must be signed with; the sign-in replaces it with the one it receives.</summary>
        public string? ExpectedKey { get; set; } = PublicKey;
        public byte[]? Uploaded { get; private set; }
        public JsonNode? Exchanged { get; private set; }

        /// <summary>A token the sandbox answers 401 to.</summary>
        public string? RefuseToken { get; init; }

        public string IssuedToken { get; init; } = "dfdev_secret";
        private int _polls;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri!.PathAndQuery}");
            Tokens.Add(request.Headers.Authorization?.Parameter);
            var path = request.RequestUri.AbsolutePath;
            if (request.Headers.Authorization is not null
                && !_proofs.Verify(request.Headers.TryGetValues(DeveloperProof.HeaderName, out var proof) ? proof.First() : null, ExpectedKey, request.Method.Method, request.RequestUri.PathAndQuery, out _))
                Unproven.Add($"{request.Method} {request.RequestUri.PathAndQuery}");
            if (request.Method == HttpMethod.Post && path.EndsWith("/_dev/token"))
            {
                Exchanged = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                ExpectedKey = Exchanged?["publicKey"]?.GetValue<string>();
                return Json(HttpStatusCode.OK, new JsonObject { ["token"] = IssuedToken, ["expiresAt"] = "2027-01-18T10:00:00+00:00" });
            }
            if (RefuseToken is not null && request.Headers.Authorization?.Parameter == RefuseToken)
                return Json(HttpStatusCode.Unauthorized, new JsonObject { ["error"] = new JsonObject { ["code"] = "DF0521", ["message"] = "Unknown or expired developer token. (DF0521)" } });
            if (request.Method == HttpMethod.Delete && path.EndsWith("/_dev/token"))
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            if (request.Method == HttpMethod.Post && path.EndsWith("/_dev/packages"))
            {
                Uploaded = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
                return Json(HttpStatusCode.Accepted, Describe("Uploaded", []));
            }
            if (request.Method == HttpMethod.Get && path.EndsWith($"/_dev/packages/{Package}"))
                return Json(HttpStatusCode.OK, ++_polls < 2
                    ? Describe("Validating", [])
                    : Describe(final, final == "Installed" ? ["OK  Valid.", "WARN No symbols (PDB) for Contoso.Sales (DF0430)", "OK  Installed."] : ["ERR DF0001: the table has no key."]));
            if (request.Method == HttpMethod.Post && path.EndsWith("/_dev/debug"))
                return Json(HttpStatusCode.OK, new JsonObject { ["session"] = Session.ToString(), ["environment"] = "default/sandbox", ["token"] = "debug-token", ["expiresAt"] = "2026-12-19T10:30:00+00:00" });
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static JsonObject Describe(string status, string[] report) => new()
        {
            ["id"] = Package.ToString(), ["extensionId"] = "contoso.sales", ["version"] = "1.0.0", ["status"] = status,
            ["report"] = new JsonArray([.. report.Select(r => (JsonNode)r)]),
        };

        private static byte[] Zip(params (string Name, string Content)[] entries)
        {
            using var buffer = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create))
                foreach (var (name, content) in entries)
                    using (var writer = new StreamWriter(zip.CreateEntry(name).Open()))
                        writer.Write(content);
            return buffer.ToArray();
        }

        private static HttpResponseMessage Json(HttpStatusCode status, JsonNode body) => new(status) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
    }
}
