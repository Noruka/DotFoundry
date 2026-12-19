using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DotFoundry.Cli;

/// <summary>
/// <c>dotnet dotfoundry symbols &lt;environment address&gt;</c>: connects an extension project to an environment's symbol
/// feed. Reads what the environment runs (its manifest), adds the feed to the project's <c>nuget.config</c> with the API
/// client's id and the secret taken from <c>DOTFOUNDRY_CLIENT_SECRET</c> when NuGet runs (never written to the file),
/// and warns if the project references another DotFoundry.Sdk version than the environment's.
/// </summary>
public static partial class SymbolsCommand
{
    public const string ClientIdVariable = "DOTFOUNDRY_CLIENT_ID";
    public const string SecretVariable = "DOTFOUNDRY_CLIENT_SECRET";

    public static void Usage(TextWriter output)
    {
        output.WriteLine("Usage: dotnet dotfoundry symbols <environment address> [options]");
        output.WriteLine();
        output.WriteLine("  <environment address>     https://<instance>/<organization>/<environment>");
        output.WriteLine($"  --client-id <id>          API client allowed to open Symbol packages. Default: {ClientIdVariable}.");
        output.WriteLine("  --project <folder>        Folder of the extension project (where nuget.config goes). Default: current folder.");
        output.WriteLine("  --source-name <name>      Name of the package source. Default: dotfoundry-<organization>-<environment>.");
        output.WriteLine();
        output.WriteLine($"The client secret is read from {SecretVariable}, also when NuGet restores.");
    }

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, Func<string, string?> environment,
        HttpMessageHandler? handler = null, CancellationToken cancellationToken = default)
    {
        string? address = null, clientId = null, project = null, sourceName = null;
        for (var i = 0; i < args.Length; i++)
        {
            string Value() => i + 1 < args.Length ? args[++i] : throw new CliException(CliErrors.InvalidArguments, Texts.T("The option {0} needs a value.", args[i]));
            switch (args[i])
            {
                case "--client-id": clientId = Value(); break;
                case "--project": project = Value(); break;
                case "--source-name": sourceName = Value(); break;
                default:
                    if (args[i].StartsWith('-') || address is not null)
                        throw new CliException(CliErrors.InvalidArguments, Texts.T("Unknown option '{0}'.", args[i]));
                    address = args[i];
                    break;
            }
        }
        if (address is null)
            throw new CliException(CliErrors.InvalidArguments, Texts.T("The environment address is missing: dotnet dotfoundry symbols https://<instance>/<organization>/<environment>."));
        if (!Uri.TryCreate(address.TrimEnd('/'), UriKind.Absolute, out var root) || root.Scheme is not ("https" or "http")
            || root.AbsolutePath.Trim('/').Split('/') is not [var tenant, var name] || tenant.Length == 0)
            throw new CliException(CliErrors.InvalidArguments, Texts.T("'{0}' is not an environment address: use https://<instance>/<organization>/<environment>.", address));
        clientId ??= environment(ClientIdVariable);
        var secret = environment(SecretVariable);
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrEmpty(secret))
            throw new CliException(CliErrors.SymbolsFailed, Texts.T("Set the API client: --client-id (or {0}) and the secret in {1}.", ClientIdVariable, SecretVariable));
        project = Path.GetFullPath(project ?? ".");
        if (!Directory.Exists(project))
            throw new CliException(CliErrors.SymbolsFailed, Texts.T("The folder '{0}' does not exist.", project));
        sourceName ??= $"dotfoundry-{tenant}-{name}".ToLowerInvariant();

        var manifest = await ReadManifestAsync(new Uri(root + "/_feed/manifest.json"), clientId, secret, handler, cancellationToken);
        output.WriteLine(Texts.T("Environment {0}: DotFoundry {1}.", manifest.Environment, manifest.PlatformVersion));
        var width = Math.Max(10, manifest.Packages.Max(p => p.Id.Length) + 2);
        foreach (var package in manifest.Packages)
            output.WriteLine($"  {package.Id.PadRight(width)}{package.Version,-14}{(!package.ShowsCode ? Texts.T("code hidden") : package.HasSymbols ? Texts.T("symbols") : Texts.T("no symbols"))}");

        var config = Path.Combine(project, "nuget.config");
        WriteConfig(config, sourceName, manifest.Feed, clientId);
        output.WriteLine(Texts.T("Added the source {0} to {1}.", sourceName, config));

        foreach (var (file, version) in SdkReferences(project))
            if (!string.Equals(version, manifest.PlatformVersion, StringComparison.OrdinalIgnoreCase))
                error.WriteLine(Texts.T("warning: {0} references DotFoundry.Sdk {1}, the environment runs {2}.", Path.GetRelativePath(project, file), version, manifest.PlatformVersion));
        output.WriteLine(Texts.T("Next: set {0} and run dotnet restore.", SecretVariable));
        return 0;
    }

    public sealed record Manifest(string Environment, string PlatformVersion, string Feed, IReadOnlyList<ManifestPackage> Packages);

    public sealed record ManifestPackage(string Id, string Version, string Kind, string Name, bool HasSymbols, bool ShowsCode = true);

    private static async Task<Manifest> ReadManifestAsync(Uri address, string clientId, string secret, HttpMessageHandler? handler, CancellationToken cancellationToken)
    {
        using var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{secret}")));
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new CliException(CliErrors.SymbolsFailed, Texts.T("Could not reach {0}: {1}", address, ex.Message));
        }
        using (response)
        {
            if (response.StatusCode is HttpStatusCode.Unauthorized)
                throw new CliException(CliErrors.SymbolsFailed, Texts.T("The instance rejected the client id or secret."));
            if (!response.IsSuccessStatusCode)
                throw new CliException(CliErrors.SymbolsFailed, Texts.T("The symbol feed answered {0}: {1}", (int)response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken)));
            var manifest = await response.Content.ReadFromJsonAsync(cancellationToken);
            return manifest ?? throw new CliException(CliErrors.SymbolsFailed, Texts.T("The symbol feed answered something that is not its manifest."));
        }
    }

    private static async Task<Manifest?> ReadFromJsonAsync(this HttpContent content, CancellationToken cancellationToken)
    {
        try
        {
            return await JsonSerializer.DeserializeAsync<Manifest>(await content.ReadAsStreamAsync(cancellationToken), new JsonSerializerOptions(JsonSerializerDefaults.Web), cancellationToken);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Adds or replaces the source and its credentials in <paramref name="path"/>, keeping everything else; a new file also
    /// gets nuget.org for the rest of the packages. The password is the <c>%DOTFOUNDRY_CLIENT_SECRET%</c> variable.
    /// </summary>
    public static void WriteConfig(string path, string sourceName, string feed, string clientId)
    {
        var document = File.Exists(path)
            ? XDocument.Load(path)
            : new XDocument(new XElement("configuration", new XElement("packageSources", new XElement("add", new XAttribute("key", "nuget.org"), new XAttribute("value", "https://api.nuget.org/v3/index.json")))));
        var configuration = document.Root!;
        var sources = configuration.Element("packageSources") ?? Add(configuration, "packageSources");
        sources.Elements("add").Where(e => (string?)e.Attribute("key") == sourceName).Remove();
        sources.Add(new XElement("add", new XAttribute("key", sourceName), new XAttribute("value", feed)));
        var credentials = configuration.Element("packageSourceCredentials") ?? Add(configuration, "packageSourceCredentials");
        var element = XmlConvert(sourceName);
        credentials.Elements(element).Remove();
        credentials.Add(new XElement(element,
            new XElement("add", new XAttribute("key", "Username"), new XAttribute("value", clientId)),
            new XElement("add", new XAttribute("key", "ClearTextPassword"), new XAttribute("value", $"%{SecretVariable}%")),
            new XElement("add", new XAttribute("key", "ValidAuthenticationTypes"), new XAttribute("value", "basic"))));
        document.Save(path);
    }

    private static XElement Add(XElement parent, string name)
    {
        var element = new XElement(name);
        parent.Add(element);
        return element;
    }

    // NuGet names the credentials element after the source, with spaces written as _x0020_.
    private static string XmlConvert(string name) => System.Xml.XmlConvert.EncodeLocalName(name);

    /// <summary>Every DotFoundry.Sdk version the project's files reference (csproj and Directory.Packages.props).</summary>
    private static IEnumerable<(string File, string Version)> SdkReferences(string project)
    {
        foreach (var file in Directory.EnumerateFiles(project, "*.csproj", SearchOption.AllDirectories)
                     .Concat(Directory.EnumerateFiles(project, "Directory.Packages.props", SearchOption.AllDirectories))
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
            foreach (Match match in SdkReference().Matches(File.ReadAllText(file)))
                yield return (file, match.Groups[1].Value);
    }

    [GeneratedRegex("Include=\"DotFoundry\\.Sdk\"\\s+Version=\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex SdkReference();
}
