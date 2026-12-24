using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DotFoundry.Cli;

/// <summary>
/// <c>dotnet dotfoundry publish [target]</c>: packs the extension in the current folder, checks it like
/// <c>dotnet dotfoundry check</c>, uploads it to a sandbox, waits until it is validated and installed, and prints the
/// validation report. The first time, it signs in through the browser: the developer approves it with their usual
/// sign-in and the command line gets a developer token for that sandbox, saved outside the project. With <c>--debug</c> it
/// then opens a live debug session on the developer's next browser session, writes what VS Code needs to attach to
/// <c>obj/dotfoundry/debug-session.json</c> and opens the sandbox in the browser. The targets (instance address and
/// sandbox) are in the project's <c>dotfoundry.json</c>.
/// </summary>
public static class PublishCommand
{
    public const string ConfigFile = "dotfoundry.json";
    public const string TokenVariable = "DOTFOUNDRY_DEV_TOKEN";

    /// <summary>The private key (PKCS#8, base64) the token in <see cref="TokenVariable"/> was issued to.</summary>
    public const string KeyVariable = "DOTFOUNDRY_DEV_KEY";

    /// <summary>The header with the proof that a request comes from the computer the token was issued to.</summary>
    public const string ProofHeader = "DotFoundry-Proof";

    /// <summary>Where VS Code reads the live session to attach to, relative to the project.</summary>
    public static readonly string SessionFile = Path.Combine("obj", "dotfoundry", "debug-session.json");

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static void Usage(TextWriter output)
    {
        output.WriteLine("Usage: dotnet dotfoundry publish [target] [options]");
        output.WriteLine();
        output.WriteLine($"  [target]                  A target of {ConfigFile}. Default: its defaultTarget, or the only one.");
        output.WriteLine($"  --project <folder>        Folder of the extension (with {ConfigFile} and the .csproj). Default: current folder.");
        output.WriteLine("  --url <address>           Instance address, instead of the target's.");
        output.WriteLine("  --environment <org/env>   Sandbox, instead of the target's.");
        output.WriteLine("  --sign-out                Revoke and forget the developer token of the sandbox, then stop.");
        output.WriteLine("  --debug                   Then open a live debug session and the browser; VS Code attaches to it.");
        output.WriteLine("  --open                    Then open the sandbox in the browser.");
        output.WriteLine("  --timeout <seconds>       How long to wait for validation and installation. Default: 300.");
        output.WriteLine("  -v, --verbose             Print the whole validation report (schema changes included), not only warnings and errors.");
        output.WriteLine();
        output.WriteLine("The first time, the browser opens to sign in to the instance and allow publishing. The developer token it gives lasts");
        output.WriteLine("a few hours and only works together with a key created on this computer; both are saved for the sandbox in");
        output.WriteLine($"~/.dotfoundry/tokens.json, readable only by you. {TokenVariable} and {KeyVariable} override them (for example in a pipeline).");
    }

    /// <summary>The target to publish to: instance address and sandbox (<c>organization/environment</c>).</summary>
    public sealed record Target(string Name, Uri Url, string Tenant, string Environment)
    {
        public string Key => $"{Url.GetLeftPart(UriPartial.Authority)}/{Tenant}/{Environment}".ToLowerInvariant();

        public Uri At(string relative) => new($"{Url.GetLeftPart(UriPartial.Authority)}{Url.AbsolutePath.TrimEnd('/')}/{Tenant}/{Environment}/{relative}");
    }

    /// <summary>What the command needs from outside, replaceable in tests.</summary>
    public sealed class Host
    {
        public Func<string, string?> Environment { get; init; } = System.Environment.GetEnvironmentVariable;

        /// <summary>Folder of the saved tokens.</summary>
        public string Home { get; init; } = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), ".dotfoundry");

        public HttpMessageHandler? Handler { get; init; }

        /// <summary>Packs the project into the folder; returns the exit code and the output.</summary>
        public Func<string, string, CancellationToken, Task<(int ExitCode, string Output)>> Pack { get; init; } = PackAsync;

        public Action<string> OpenBrowser { get; init; } = OpenInBrowser;

        /// <summary>Checks the built extension like <c>dotnet dotfoundry check</c>; returns the exit code.</summary>
        public Func<string, TextWriter, TextWriter, int> Check { get; init; } = ExtensionCheck.Run;

        /// <summary>How long to wait for the developer to approve the sign-in in the browser.</summary>
        public TimeSpan SignInTimeout { get; init; } = TimeSpan.FromMinutes(5);

        public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);
    }

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, Host? host = null, CancellationToken cancellationToken = default)
    {
        host ??= new Host();
        string? targetName = null, project = null, url = null, environment = null;
        bool debug = false, open = false, verbose = false, signOut = false;
        var timeout = TimeSpan.FromSeconds(300);
        for (var i = 0; i < args.Length; i++)
        {
            string Value() => i + 1 < args.Length ? args[++i] : throw new CliException(CliErrors.InvalidArguments, Texts.T("The option {0} needs a value.", args[i]));
            switch (args[i])
            {
                case "--project": project = Value(); break;
                case "--url": url = Value(); break;
                case "--environment": environment = Value(); break;
                case "--sign-out": signOut = true; break;
                case "--debug": debug = true; break;
                case "--open": open = true; break;
                case "-v" or "--verbose": verbose = true; break;
                case "--timeout":
                    var seconds = Value();
                    timeout = int.TryParse(seconds, out var s) && s > 0 ? TimeSpan.FromSeconds(s)
                        : throw new CliException(CliErrors.InvalidArguments, Texts.T("The option {0} needs a number of seconds, not '{1}'.", "--timeout", seconds));
                    break;
                default:
                    if (args[i].StartsWith('-') || targetName is not null)
                        throw new CliException(CliErrors.InvalidArguments, Texts.T("Unknown option '{0}'.", args[i]));
                    targetName = args[i];
                    break;
            }
        }
        project = Path.GetFullPath(project ?? ".");
        if (!Directory.Exists(project))
            throw new CliException(CliErrors.PublishFailed, Texts.T("The folder '{0}' does not exist.", project));
        var target = ResolveTarget(project, targetName, url, environment);
        var tokens = new TokenStore(host.Home);
        using var signer = new ProofSigner(host.Handler);
        using var http = new HttpClient(signer, disposeHandler: false);
        if (signOut)
        {
            if (tokens.Find(target.Key) is { } saved)
            {
                http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", saved.Token);
                signer.Use(saved.Key);
                try
                {
                    await SendAsync(http, HttpMethod.Delete, target.At("_dev/token"), null, cancellationToken);
                }
                catch (TokenRejectedException)
                {
                    // Already expired or revoked on the instance: forgetting it here is all that is left.
                }
                tokens.Remove(target.Key);
            }
            output.WriteLine(Texts.T("Signed out of {0}/{1}.", target.Tenant, target.Environment));
            return 0;
        }

        var csproj = ProjectFile(project);
        var packages = Path.Combine(project, "obj", "dotfoundry", "publish");
        if (Directory.Exists(packages))
            Directory.Delete(packages, recursive: true);
        Directory.CreateDirectory(packages);
        output.WriteLine(Texts.T("Packing {0}…", Path.GetFileName(csproj)));
        var (exitCode, packOutput) = await host.Pack(csproj, packages, cancellationToken);
        if (exitCode != 0)
        {
            error.WriteLine(packOutput.TrimEnd());
            throw new CliException(CliErrors.PublishFailed, Texts.T("dotnet pack failed (exit code {0}).", exitCode));
        }
        var nupkg = Directory.EnumerateFiles(packages, "*.nupkg").Where(f => !f.EndsWith(".symbols.nupkg", StringComparison.OrdinalIgnoreCase)).ToList() switch
        {
            [var single] => single,
            [] => throw new CliException(CliErrors.PublishFailed, Texts.T("dotnet pack did not produce a .nupkg.")),
            var several => throw new CliException(CliErrors.PublishFailed, Texts.T("dotnet pack produced several packages: {0}.", string.Join(", ", several.Select(Path.GetFileName)))),
        };

        // Model errors and forbidden APIs stop here, before anything reaches the instance.
        var assembly = BuiltAssembly(project, nupkg);
        if (host.Check(assembly, output, error) != 0)
            throw new CliException(CliErrors.PackageRejected, Texts.T("The check found errors: nothing was uploaded."));

        var fixedToken = host.Environment(TokenVariable) is { Length: > 0 } variable ? variable : null;
        var credentials = fixedToken is not null
            ? new SavedToken(fixedToken, host.Environment(KeyVariable) is { Length: > 0 } key ? key
                : throw new CliException(CliErrors.InvalidArguments, Texts.T("{0} needs {1}: the private key the token was issued to.", TokenVariable, KeyVariable)))
            : tokens.Find(target.Key) ?? await SignInAsync(target, tokens, http, host, output, cancellationToken);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credentials.Token);
        signer.Use(credentials.Key);
        output.WriteLine(Texts.T("Uploading {0} to {1}/{2} ({3})…", Path.GetFileName(nupkg), target.Tenant, target.Environment, target.Url.GetLeftPart(UriPartial.Authority)));
        var bytes = await File.ReadAllBytesAsync(nupkg, cancellationToken);
        JsonObject package;
        try
        {
            package = await UploadAsync(http, target, nupkg, bytes, cancellationToken);
        }
        catch (TokenRejectedException) when (fixedToken is null)
        {
            // The saved token expired or was revoked: sign in again once.
            tokens.Remove(target.Key);
            output.WriteLine(Texts.T("The saved developer token is no longer valid."));
            credentials = await SignInAsync(target, tokens, http, host, output, cancellationToken);
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credentials.Token);
            signer.Use(credentials.Key);
            package = await UploadAsync(http, target, nupkg, bytes, cancellationToken);
        }

        var id = package["id"]!.GetValue<string>();
        var status = package["status"]!.GetValue<string>();
        var deadline = DateTime.UtcNow + timeout;
        var shown = status;
        output.WriteLine($"{package["extensionId"]!.GetValue<string>()} {package["version"]!.GetValue<string>()}: {Texts.T(status)}");
        while (status is "Uploaded" or "Validating" or "Valid")
        {
            if (DateTime.UtcNow > deadline)
                throw new CliException(CliErrors.PublishFailed, Texts.T("The package is still {0} after {1} seconds: check the Extensions page of the sandbox.", Texts.T(status), (int)timeout.TotalSeconds));
            await Task.Delay(host.PollInterval, cancellationToken);
            package = await SendAsync(http, HttpMethod.Get, target.At($"_dev/packages/{id}"), null, cancellationToken);
            status = package["status"]!.GetValue<string>();
            if (status != shown)
            {
                output.WriteLine($"{package["extensionId"]!.GetValue<string>()} {package["version"]!.GetValue<string>()}: {Texts.T(status)}");
                shown = status;
            }
        }
        // The report also lists every schema change; warnings and errors are what the developer acts on.
        foreach (var line in (package["report"]?.AsArray() ?? []).Select(l => l!.GetValue<string>()))
        {
            if (line.StartsWith("ERR", StringComparison.Ordinal))
                error.WriteLine("  " + line);
            else if (verbose || line.StartsWith("WARN", StringComparison.Ordinal))
                output.WriteLine("  " + line);
        }
        if (status != "Installed")
            throw new CliException(CliErrors.PackageRejected, status == "NeedsConsent"
                ? Texts.T("The package uses libraries a super administrator must consent to on the Extensions page of the sandbox.")
                : Texts.T("The package was not installed: {0}.", Texts.T(status)));
        output.WriteLine(Texts.T("Installed in {0}/{1}. Open pages ask to reload.", target.Tenant, target.Environment));

        var page = target.At(string.Empty).ToString();
        if (debug)
        {
            var session = await SendAsync(http, HttpMethod.Post, target.At("_dev/debug"), JsonContent(new JsonObject { ["minutes"] = 30 }), cancellationToken);
            var file = Path.Combine(project, SessionFile);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, new JsonObject
            {
                ["address"] = target.Url.GetLeftPart(UriPartial.Authority) + target.Url.AbsolutePath.TrimEnd('/'),
                ["environment"] = session["environment"]!.GetValue<string>(),
                ["session"] = session["session"]!.GetValue<string>(),
                ["token"] = session["token"]!.GetValue<string>(),
                ["expiresAt"] = session["expiresAt"]?.ToString(),
            }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
            output.WriteLine(Texts.T("Live debug session {0} open until {1}: the next browser tab you open in the sandbox stops at your breakpoints.",
                session["session"]!.GetValue<string>(), session["expiresAt"]?.ToString() ?? "?"));
        }
        if (debug || open)
        {
            output.WriteLine(Texts.T("Opening {0}", page));
            host.OpenBrowser(page);
        }
        return 0;
    }

    private static Task<JsonObject> UploadAsync(HttpClient http, Target target, string nupkg, byte[] bytes, CancellationToken cancellationToken)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return SendAsync(http, HttpMethod.Post, target.At($"_dev/packages?file={Uri.EscapeDataString(Path.GetFileName(nupkg))}"), content, cancellationToken);
    }

    /// <summary>
    /// The extension's assembly as the build left it, next to the extensions it depends on: the one the package carries
    /// under <c>lib/</c>, in <c>bin/Debug/&lt;framework&gt;</c>.
    /// </summary>
    private static string BuiltAssembly(string project, string nupkg)
    {
        string? entry;
        using (var zip = ZipFile.OpenRead(nupkg))
            entry = zip.Entries.Select(e => e.FullName.Split('/')).FirstOrDefault(p => p is ["lib", _, var file] && file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) is [_, var framework, var name]
                ? Path.Combine(project, "bin", "Debug", framework, name) : null;
        return entry is not null && File.Exists(entry) ? entry
            : throw new CliException(CliErrors.PublishFailed, Texts.T("Could not find the built extension in {0}.", Path.Combine(project, "bin", "Debug")));
    }

    /// <summary>
    /// Opens the instance's approval screen in the browser and waits on a loopback address for the one-time code, then
    /// exchanges it with the PKCE verifier and a new public key for a developer token, which it saves with the private key
    /// for the sandbox.
    /// </summary>
    private static async Task<SavedToken> SignInAsync(Target target, TokenStore tokens, HttpClient http, Host host, TextWriter output, CancellationToken cancellationToken)
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        var redirect = $"http://127.0.0.1:{port}/";
        using var listener = new HttpListener();
        listener.Prefixes.Add(redirect);
        try
        {
            listener.Start();
        }
        catch (HttpListenerException ex)
        {
            throw new CliException(CliErrors.PublishFailed, Texts.T("Could not listen on {0} for the sign-in: {1}", redirect, ex.Message));
        }
        var address = $"{target.Url.GetLeftPart(UriPartial.Authority)}{target.Url.AbsolutePath.TrimEnd('/')}/account/developer-authorize"
            + $"?environment={Uri.EscapeDataString($"{target.Tenant}/{target.Environment}")}&redirect_uri={Uri.EscapeDataString(redirect)}"
            + $"&state={state}&code_challenge={challenge}&code_challenge_method=S256";
        output.WriteLine(Texts.T("Sign in to {0} in the browser and allow publishing to {1}/{2}. If it does not open, go to:", target.Url.GetLeftPart(UriPartial.Authority), target.Tenant, target.Environment));
        output.WriteLine("  " + address);
        host.OpenBrowser(address);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(host.SignInTimeout);
        string? code = null, failure = null;
        while (code is null && failure is null)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().WaitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new CliException(CliErrors.PublishFailed, Texts.T("Nobody allowed publishing in the browser within {0} minutes.", (int)host.SignInTimeout.TotalMinutes));
            }
            var query = context.Request.QueryString;
            // Anything without our state (a favicon, another page) is not the answer.
            var answered = query["state"] == state;
            if (answered)
            {
                code = query["code"];
                failure = code is null ? query["error"] ?? "no code" : null;
            }
            var page = Encoding.UTF8.GetBytes(answered
                ? Texts.T("DotFoundry: you can close this window and go back to the command line.")
                : "DotFoundry");
            context.Response.ContentType = "text/plain; charset=utf-8";
            context.Response.StatusCode = answered ? 200 : 404;
            await context.Response.OutputStream.WriteAsync(page, cancellationToken);
            context.Response.Close();
        }
        if (failure is not null)
            throw new CliException(CliErrors.PublishFailed, Texts.T("Publishing was not allowed in the browser ({0}).", failure));

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var issued = await SendAsync(http, HttpMethod.Post, target.At("_dev/token"), JsonContent(new JsonObject
        {
            ["code"] = code,
            ["codeVerifier"] = verifier,
            ["redirectUri"] = redirect,
            ["description"] = $"dotnet dotfoundry on {System.Environment.MachineName}",
            ["publicKey"] = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
        }), cancellationToken);
        var saved = new SavedToken(issued["token"]!.GetValue<string>(), Convert.ToBase64String(key.ExportPkcs8PrivateKey()));
        tokens.Save(target.Key, saved);
        output.WriteLine(Texts.T("Signed in: the developer token for {0}/{1} is saved until {2}.", target.Tenant, target.Environment, issued["expiresAt"]?.ToString() ?? "?"));
        return saved;
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The target: the named or default one of <c>dotfoundry.json</c>, with the options on top.</summary>
    public static Target ResolveTarget(string project, string? name, string? url, string? environment)
    {
        JsonObject? chosen = null;
        var path = Path.Combine(project, ConfigFile);
        if (File.Exists(path))
        {
            JsonObject config;
            try
            {
                config = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                    ?? throw new CliException(CliErrors.PublishFailed, Texts.T("{0} is not a JSON object.", path));
            }
            catch (JsonException ex)
            {
                throw new CliException(CliErrors.PublishFailed, Texts.T("{0} cannot be read: {1}", path, ex.Message));
            }
            var targets = config["targets"] as JsonObject ?? [];
            name ??= config["defaultTarget"]?.GetValue<string>() ?? (targets.Count == 1 ? targets.First().Key : null);
            if (name is not null)
                chosen = targets[name] as JsonObject
                    ?? throw new CliException(CliErrors.PublishFailed, Texts.T("{0} has no target '{1}'.", ConfigFile, name));
        }
        else if (name is not null)
            throw new CliException(CliErrors.PublishFailed, Texts.T("There is no {0} in {1}.", ConfigFile, project));
        url ??= chosen?["url"]?.GetValue<string>();
        environment ??= chosen?["environment"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(environment))
            throw new CliException(CliErrors.PublishFailed, Texts.T("Say where to publish: a target in {0} (url and environment) or --url and --environment.", ConfigFile));
        if (!Uri.TryCreate(url.TrimEnd('/'), UriKind.Absolute, out var address) || address.Scheme is not ("https" or "http"))
            throw new CliException(CliErrors.PublishFailed, Texts.T("'{0}' is not an http(s) address.", url));
        if (environment.Trim('/').Split('/') is not [{ Length: > 0 } tenant, { Length: > 0 } sandbox])
            throw new CliException(CliErrors.PublishFailed, Texts.T("'{0}' is not an environment: use organization/environment, like default/sandbox.", environment));
        return new Target(name ?? "", address, tenant, sandbox);
    }

    /// <summary>The single <c>.csproj</c> in the folder (the test project lives in a subfolder).</summary>
    public static string ProjectFile(string project) => Directory.GetFiles(project, "*.csproj") switch
    {
        [var single] => single,
        [] => throw new CliException(CliErrors.PublishFailed, Texts.T("There is no .csproj in {0}.", project)),
        _ => throw new CliException(CliErrors.PublishFailed, Texts.T("There are several .csproj in {0}: run the command in the extension's own folder.", project)),
    };

    private static async Task<JsonObject> SendAsync(HttpClient http, HttpMethod method, Uri address, HttpContent? content, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, address) { Content = content };
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new CliException(CliErrors.PublishFailed, Texts.T("Could not reach {0}: {1}", address.GetLeftPart(UriPartial.Authority), ex.Message));
        }
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            JsonObject? json = null;
            try
            {
                json = body.Length == 0 ? null : JsonNode.Parse(body) as JsonObject;
            }
            catch (JsonException)
            {
            }
            if (!response.IsSuccessStatusCode)
            {
                var message = json?["error"]?["message"]?.GetValue<string>() ?? (body.Length > 0 ? body : response.ReasonPhrase);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                    throw new TokenRejectedException(Texts.T("The sandbox rejected the developer token: {0}", message));
                throw new CliException(CliErrors.PublishFailed, response.StatusCode switch
                {
                    HttpStatusCode.NotFound when json is null => Texts.T("{0} does not answer to publishing ({1}): is it a DotFoundry instance of this version?", address.GetLeftPart(UriPartial.Authority), (int)response.StatusCode),
                    _ => Texts.T("The sandbox answered {0}: {1}", (int)response.StatusCode, message),
                });
            }
            if (response.StatusCode == HttpStatusCode.NoContent)
                return [];
            return json ?? throw new CliException(CliErrors.PublishFailed, Texts.T("The sandbox answered something that is not JSON."));
        }
    }

    private static StringContent JsonContent(JsonNode body) => new(body.ToJsonString(Web), Encoding.UTF8, "application/json");

    private static async Task<(int, string)> PackAsync(string csproj, string output, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in new[] { "pack", csproj, "-c", "Debug", "-o", output, "--nologo", "-v", "q" })
            start.ArgumentList.Add(arg);
        Process process;
        try
        {
            process = Process.Start(start) ?? throw new CliException(CliErrors.PublishFailed, Texts.T("Could not run dotnet: {0}", "dotnet pack"));
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new CliException(CliErrors.PublishFailed, Texts.T("Could not run dotnet: {0}", ex.Message));
        }
        using (process)
        {
            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return (process.ExitCode, await stdout + await stderr);
        }
    }

    private static void OpenInBrowser(string address)
    {
        try
        {
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            // No browser (a container, SSH): the address is already printed.
        }
    }

    /// <summary>A developer token and the private key (PKCS#8, base64) it was issued to.</summary>
    public sealed record SavedToken(string Token, string Key);

    /// <summary>
    /// Developer tokens and their keys saved per sandbox in <c>~/.dotfoundry/tokens.json</c>, readable only by the user.
    /// An entry without a key (from an older version) is ignored, so the next publish signs in again.
    /// </summary>
    public sealed class TokenStore(string home)
    {
        private static readonly JsonSerializerOptions Indented = new(JsonSerializerDefaults.Web) { WriteIndented = true };

        private string Path => System.IO.Path.Combine(home, "tokens.json");

        public SavedToken? Find(string key) => Read().TryGetValue(key, out var saved) ? saved : null;

        public void Save(string key, SavedToken token)
        {
            var tokens = Read();
            tokens[key] = token;
            Write(tokens);
        }

        public void Remove(string key)
        {
            var tokens = Read();
            if (tokens.Remove(key))
                Write(tokens);
        }

        private void Write(Dictionary<string, SavedToken> tokens)
        {
            Directory.CreateDirectory(home);
            // Created empty and restricted first, so the key is never readable by others, not even for a moment.
            using (var file = new FileStream(Path, FileMode.Create, FileAccess.Write, FileShare.None))
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(file.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.WriteAllText(Path, JsonSerializer.Serialize(tokens, Indented));
        }

        private Dictionary<string, SavedToken> Read()
        {
            var tokens = new Dictionary<string, SavedToken>();
            try
            {
                if (!File.Exists(Path) || JsonNode.Parse(File.ReadAllText(Path)) is not JsonObject saved)
                    return tokens;
                foreach (var (target, entry) in saved)
                    if (entry is JsonObject { } item && item["token"]?.GetValue<string>() is { Length: > 0 } token && item["key"]?.GetValue<string>() is { Length: > 0 } key)
                        tokens[target] = new SavedToken(token, key);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
            }
            return tokens;
        }
    }

    /// <summary>
    /// Signs every request with the key the developer token was issued to (<see cref="ProofHeader"/>): a token copied
    /// without the key is useless.
    /// </summary>
    public sealed class ProofSigner(HttpMessageHandler? inner) : DelegatingHandler(inner ?? new HttpClientHandler())
    {
        private ECDsa? _key;

        /// <summary>The private key (PKCS#8, base64) to sign with from now on.</summary>
        public void Use(string privateKey)
        {
            var key = ECDsa.Create();
            try
            {
                key.ImportPkcs8PrivateKey(Convert.FromBase64String(privateKey), out _);
            }
            catch (Exception ex) when (ex is FormatException or CryptographicException)
            {
                key.Dispose();
                throw new CliException(CliErrors.InvalidArguments, Texts.T("The developer key is not a valid private key: {0}", ex.Message));
            }
            _key?.Dispose();
            _key = key;
        }

        /// <summary>The proof header for a request, as the instance checks it.</summary>
        public static string Proof(ECDsa key, string method, string pathAndQuery, DateTimeOffset now)
        {
            var timestamp = now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            var signature = key.SignData(Encoding.UTF8.GetBytes($"{method.ToUpperInvariant()}\n{pathAndQuery}\n{timestamp}\n{nonce}"), HashAlgorithmName.SHA256);
            return $"t={timestamp};n={nonce};s={Convert.ToBase64String(signature)}";
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_key is not null && request.RequestUri is { } address)
            {
                request.Headers.Remove(ProofHeader);
                request.Headers.TryAddWithoutValidation(ProofHeader, Proof(_key, request.Method.Method, address.PathAndQuery, DateTimeOffset.UtcNow));
            }
            return base.SendAsync(request, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _key?.Dispose();
            // The test handler belongs to the caller.
            if (inner is null)
                base.Dispose(disposing);
        }
    }
}

/// <summary>The instance answered 401 to a developer token: expired, revoked or for another sandbox.</summary>
public sealed class TokenRejectedException(string message) : CliException(CliErrors.PublishFailed, message);
