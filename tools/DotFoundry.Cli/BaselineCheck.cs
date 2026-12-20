using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using DotFoundry.Metadata;

namespace DotFoundry.Cli;

/// <summary>
/// What <c>check</c> compares the extension with: a <c>.nupkg</c> or a published version (<see cref="Baseline"/>; by
/// default the highest one up to the current version in <see cref="Source"/>), or nothing (<see cref="Disabled"/>).
/// </summary>
public sealed record BaselineOptions(string? Baseline = null, string Source = BaselineOptions.NuGetOrg, bool Disabled = false)
{
    public const string NuGetOrg = "https://api.nuget.org/v3/index.json";

    /// <summary>For tests: answers the feed's requests instead of the network.</summary>
    public HttpMessageHandler? Handler { get; init; }
}

/// <summary>
/// The second half of <c>check</c>: compiles the model of the previous version of the extension (its package, from a file
/// or a feed) with the same dependencies and reports what the new version breaks (<see cref="ModelCompatibility"/>). Data
/// changes are always errors; the others are errors unless the major version goes up (the minor one before 1.0), and then
/// warnings. Returns 0 with no errors and 1 otherwise.
/// </summary>
public static class BaselineCheck
{
    public static async Task<int> RunAsync(MetadataModel model, Assembly extension, IReadOnlyList<Assembly> dependencies, BaselineOptions options,
        TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var id = extension.GetCustomAttribute<DotFoundry.Extensions.ExtensionAttribute>()!.Id;
        var current = model.Extensions.First(e => e.Id == id);
        var version = Normalize(current.Version);
        var (package, label) = await FindAsync(id, version, options, output, cancellationToken);
        if (package is null)
            return 0;

        MetadataModel baseline;
        Version baselineVersion;
        try
        {
            var context = new PackageLoadContext(package, Path.GetDirectoryName(extension.Location)!);
            var previous = context.Extension(id, extension.GetName().Name!)
                ?? throw new InvalidDataException(Texts.T("the package does not contain the extension {0}.", id));
            var previousDependencies = dependencies.Select(d => context.LoadFromAssemblyName(d.GetName())).ToList();
            baseline = MetadataCompiler.Compile([.. previousDependencies, previous]);
            baselineVersion = Normalize(baseline.Extensions.First(e => e.Id == id).Version);
        }
        catch (Exception ex) when (ex is not CliException and not OperationCanceledException)
        {
            var reason = ex is MetadataException metadata ? metadata.Errors[0].ToString() : ex.Message;
            return Unavailable(options, output, Texts.T("The previous version ({0}) cannot be compiled with this version of the platform: {1}", label, reason.TrimEnd('.') + "."));
        }

        var issues = ModelCompatibility.Compare(baseline, model, id);
        var allowed = ModelCompatibility.AllowsBreakingChanges(baselineVersion, version);
        var errors = 0;
        foreach (var issue in issues)
        {
            if (issue.Data || !allowed)
            {
                error.WriteLine($"error {issue}");
                errors++;
            }
            else
                output.WriteLine($"warning {issue}");
        }
        var contract = issues.Count(i => !i.Data);
        if (contract > 0 && !allowed)
        {
            error.WriteLine($"error {CompatibilityErrors.VersionTooLow}: " + Texts.T("{0} change(s) above break extensions or clients that use version {1}: raise the version to {2} so they know, or keep what they use.",
                contract, baselineVersion.ToString(3), ModelCompatibility.NextBreakingVersion(baselineVersion).ToString(3)));
            errors++;
        }
        var file = Path.GetFileName(extension.Location);
        if (issues.Count == 0)
            output.WriteLine(Texts.T("{0}: compared with {1}: nothing breaks.", file, label));
        else if (errors == 0)
            output.WriteLine(Texts.T("{0}: compared with {1}: {2} breaking change(s), announced by the new major version.", file, label, issues.Count));
        else
            error.WriteLine(Texts.T("{0}: compared with {1}: {2} breaking change(s).", file, label, issues.Count));
        return errors > 0 ? 1 : 0;
    }

    /// <summary>The previous package and how to name it, or null when there is none to compare with.</summary>
    private static async Task<(byte[]? Package, string Label)> FindAsync(string id, Version version, BaselineOptions options, TextWriter output, CancellationToken cancellationToken)
    {
        if (options.Baseline is { } given && (given.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) || File.Exists(given)))
        {
            var path = Path.GetFullPath(given);
            if (!File.Exists(path))
                throw new CliException(CompatibilityErrors.BaselineUnavailable, Texts.T("The package {0} does not exist.", path));
            return (await File.ReadAllBytesAsync(path, cancellationToken), Path.GetFileName(path));
        }

        using var feed = PackageFeed.Create(options.Source, options.Handler);
        if (options.Baseline is { } requested)
        {
            if (ParseVersion(requested) is null)
                throw new CliException(CliErrors.InvalidArguments, Texts.T("The option {0} needs a .nupkg file or a version, not '{1}'.", "--baseline", requested));
            try
            {
                return (await feed.DownloadAsync(id, requested, cancellationToken)
                    ?? throw new CliException(CompatibilityErrors.BaselineUnavailable, Texts.T("Version {0} of {1} is not in {2}.", requested, id, options.Source)),
                    $"{id} {requested}");
            }
            catch (Exception ex) when (Unreachable(ex))
            {
                throw new CliException(CompatibilityErrors.BaselineUnavailable, Texts.T("Could not read {0}: {1}", options.Source, ex.Message));
            }
        }

        try
        {
            var previous = (await feed.VersionsAsync(id, cancellationToken))
                .Select(v => (Text: v, Version: ParseVersion(v)))
                .Where(v => v.Version is not null && v.Version <= version)
                .OrderByDescending(v => v.Version)
                .FirstOrDefault();
            if (previous.Text is null)
            {
                output.WriteLine(Texts.T("{0} has no published version up to {1} in {2}: nothing to compare with (use --baseline to name one).", id, version.ToString(3), options.Source));
                return (null, "");
            }
            var package = await feed.DownloadAsync(id, previous.Text, cancellationToken);
            if (package is null)
                Unavailable(options, output, Texts.T("{0} lists version {1} of {2} but does not serve it.", options.Source, previous.Text, id));
            return (package, $"{id} {previous.Text}");
        }
        catch (Exception ex) when (Unreachable(ex))
        {
            Unavailable(options, output, Texts.T("Could not read {0}: {1}", options.Source, ex.Message));
            return (null, "");
        }
    }

    /// <summary>Without <c>--baseline</c>, a feed that cannot be read or a version that cannot be compiled is a warning, not a failure.</summary>
    private static int Unavailable(BaselineOptions options, TextWriter output, string message)
    {
        if (options.Baseline is not null)
            throw new CliException(CompatibilityErrors.BaselineUnavailable, message);
        output.WriteLine($"warning {CompatibilityErrors.BaselineUnavailable}: {message} " + Texts.T("Nothing was compared with the previous version."));
        return 0;
    }

    private static bool Unreachable(Exception ex) => ex is HttpRequestException or TaskCanceledException or IOException or JsonException or InvalidDataException;

    /// <summary>A stable version (<c>1.2.0</c>), as three numbers; null for a prerelease (<c>1.2.0-beta</c>) or anything else.</summary>
    public static Version? ParseVersion(string text)
        => !text.Contains('-', StringComparison.Ordinal) && Version.TryParse(text.Split('+')[0], out var version) ? Normalize(version) : null;

    private static Version Normalize(Version version) => new(version.Major, version.Minor, Math.Max(version.Build, 0));

    /// <summary>
    /// Loads the previous version from the package's bytes. The platform comes from the tool, like in the check itself; any
    /// other assembly from the package first, then from the extension's build folder (its dependencies).
    /// </summary>
    private sealed class PackageLoadContext : AssemblyLoadContext
    {
        private readonly Dictionary<string, byte[]> _images = new(StringComparer.OrdinalIgnoreCase);
        private readonly string _folder;

        public PackageLoadContext(byte[] package, string folder) : base("dotfoundry-baseline")
        {
            _folder = folder;
            using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
            var libraries = zip.Entries
                .Where(e => e.FullName.StartsWith("lib/", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                .GroupBy(e => e.FullName.Split('/')[1], StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key.Equals("net10.0", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenByDescending(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault()
                ?? throw new InvalidDataException(Texts.T("The package has no assemblies in lib/."));
            foreach (var entry in libraries)
            {
                using var stream = entry.Open();
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                _images[Path.GetFileNameWithoutExtension(entry.Name)] = copy.ToArray();
            }
        }

        /// <summary>The extension with that id: the assembly with the same name as the current one, or any other that declares the id.</summary>
        public Assembly? Extension(string id, string assemblyName)
        {
            foreach (var name in _images.Keys.OrderBy(n => n.Equals(assemblyName, StringComparison.OrdinalIgnoreCase) ? 0 : 1))
            {
                Assembly assembly;
                try { assembly = LoadFromAssemblyName(new AssemblyName(name)); }
                catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or FileNotFoundException) { continue; }
                if (assembly.GetCustomAttribute<DotFoundry.Extensions.ExtensionAttribute>()?.Id == id)
                    return assembly;
            }
            return null;
        }

        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name is not { } simple || simple.StartsWith("DotFoundry.", StringComparison.Ordinal) || Default.Assemblies.Any(a => a.GetName().Name == simple))
                return null;
            if (_images.TryGetValue(simple, out var image))
                return LoadFromStream(new MemoryStream(image));
            var file = Path.Combine(_folder, simple + ".dll");
            return File.Exists(file) ? LoadFromAssemblyPath(file) : null;
        }
    }
}

/// <summary>Where published versions of an extension are found: a NuGet v3 feed or a folder of <c>.nupkg</c> files.</summary>
public abstract class PackageFeed : IDisposable
{
    public virtual void Dispose() { }

    /// <summary>The versions published for the package (any order); empty if it has none.</summary>
    public abstract Task<IReadOnlyList<string>> VersionsAsync(string id, CancellationToken cancellationToken);

    /// <summary>The package's bytes, or null if that version is not there.</summary>
    public abstract Task<byte[]?> DownloadAsync(string id, string version, CancellationToken cancellationToken);

    public static PackageFeed Create(string source, HttpMessageHandler? handler = null)
    {
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            return new HttpFeed(uri, handler);
        if (Directory.Exists(source))
            return new FolderFeed(Path.GetFullPath(source));
        throw new CliException(CliErrors.InvalidSource, Texts.T("The package source '{0}' is neither an http(s) URL nor an existing folder.", source));
    }

    /// <summary>A NuGet v3 feed: its service index gives the flat container (<c>PackageBaseAddress/3.0.0</c>), which lists versions and serves packages.</summary>
    private sealed class HttpFeed(Uri index, HttpMessageHandler? handler) : PackageFeed
    {
        private readonly HttpClient _http = handler is null ? new HttpClient { Timeout = TimeSpan.FromSeconds(30) } : new HttpClient(handler, disposeHandler: false);
        private Uri? _base;

        public override void Dispose() => _http.Dispose();

        public override async Task<IReadOnlyList<string>> VersionsAsync(string id, CancellationToken cancellationToken)
        {
            using var response = await _http.GetAsync(new Uri(await BaseAsync(cancellationToken), $"{id.ToLowerInvariant()}/index.json"), cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return [];
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return [.. json.RootElement.GetProperty("versions").EnumerateArray().Select(v => v.GetString()!)];
        }

        public override async Task<byte[]?> DownloadAsync(string id, string version, CancellationToken cancellationToken)
        {
            var (lowerId, lowerVersion) = (id.ToLowerInvariant(), version.ToLowerInvariant());
            using var response = await _http.GetAsync(new Uri(await BaseAsync(cancellationToken), $"{lowerId}/{lowerVersion}/{lowerId}.{lowerVersion}.nupkg"), cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return null;
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsByteArrayAsync(cancellationToken);
        }

        private async Task<Uri> BaseAsync(CancellationToken cancellationToken)
        {
            if (_base is not null)
                return _base;
            using var json = JsonDocument.Parse(await _http.GetStringAsync(index, cancellationToken));
            var address = json.RootElement.GetProperty("resources").EnumerateArray()
                .FirstOrDefault(r => r.GetProperty("@type").ValueKind == JsonValueKind.String && r.GetProperty("@type").GetString() == "PackageBaseAddress/3.0.0");
            if (address.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException(Texts.T("{0} is not a NuGet v3 feed (it has no PackageBaseAddress/3.0.0).", index));
            var text = address.GetProperty("@id").GetString()!;
            return _base = new Uri(text.EndsWith('/') ? text : text + "/");
        }
    }

    /// <summary>A folder with <c>{id}.{version}.nupkg</c> files, directly or in subfolders.</summary>
    private sealed class FolderFeed(string folder) : PackageFeed
    {
        public override Task<IReadOnlyList<string>> VersionsAsync(string id, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<string>>([.. Packages(id).Select(p => p.Version)]);

        public override async Task<byte[]?> DownloadAsync(string id, string version, CancellationToken cancellationToken)
            => Packages(id).FirstOrDefault(p => string.Equals(p.Version, version, StringComparison.OrdinalIgnoreCase)).Path is { } path
                ? await File.ReadAllBytesAsync(path, cancellationToken)
                : null;

        private IEnumerable<(string Path, string Version)> Packages(string id)
        {
            var prefix = id + ".";
            foreach (var path in Directory.EnumerateFiles(folder, "*.nupkg", SearchOption.AllDirectories))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                var version = name[prefix.Length..];
                if (version.Length > 0 && char.IsAsciiDigit(version[0]) && !version.Contains(".symbols", StringComparison.OrdinalIgnoreCase))
                    yield return (path, version);
            }
        }
    }
}
