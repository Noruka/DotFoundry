namespace DotFoundry.Cli;

/// <summary>
/// <c>dotnet dotfoundry check [path] [-c &lt;configuration&gt;] [--no-build] [--baseline &lt;package or version&gt;]
/// [--source &lt;feed&gt;] [--no-baseline]</c>. With no path it checks the extension project in the current folder; the path
/// may also be a folder, a <c>.csproj</c> or an already built <c>.dll</c>. A project is built first (unless
/// <c>--no-build</c>) and its output assembly is what <see cref="ExtensionCheck"/> checks, comparing it with the previous
/// version (<see cref="BaselineCheck"/>) unless <c>--no-baseline</c>.
/// </summary>
public static class CheckCommand
{
    public static void Usage(TextWriter output)
    {
        output.WriteLine("Usage: dotnet dotfoundry check [path] [options]");
        output.WriteLine();
        output.WriteLine("Builds the extension and compiles its model like the platform does: every DF error, plus the API allow-list.");
        output.WriteLine("path: the extension's folder or .csproj (default: the current folder), or a built .dll.");
        output.WriteLine();
        output.WriteLine("Options:");
        output.WriteLine("  -c, --configuration <name>   Configuration to build and check. Default: Debug.");
        output.WriteLine("  --no-build                   Check the last build without building again.");
        output.WriteLine("  --baseline <package|version> The previous version to compare with: a .nupkg file, or a version in the source.");
        output.WriteLine("                               Default: the highest published version up to the extension's version.");
        output.WriteLine("  --source <url|folder>        NuGet v3 feed or folder of .nupkg files with the published versions. Default: nuget.org.");
        output.WriteLine("  --no-baseline                Do not compare with a previous version.");
    }

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default,
        HttpMessageHandler? feedHandler = null)
    {
        string? path = null;
        var configuration = "Debug";
        var build = true;
        var baseline = new BaselineOptions { Handler = feedHandler };
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "-c" or "--configuration" when i + 1 < args.Length:
                    configuration = args[++i];
                    break;
                case "--no-build":
                    build = false;
                    break;
                case "--baseline" when i + 1 < args.Length:
                    baseline = baseline with { Baseline = args[++i] };
                    break;
                case "--source" when i + 1 < args.Length:
                    baseline = baseline with { Source = args[++i] };
                    break;
                case "--no-baseline":
                    baseline = baseline with { Disabled = true };
                    break;
                case var value when !value.StartsWith('-') && path is null:
                    path = value;
                    break;
                default:
                    throw new CliException(CliErrors.InvalidArguments, Texts.T("Unknown option '{0}'.", args[i]));
            }
        }
        if (baseline is { Disabled: true, Baseline: not null })
            throw new CliException(CliErrors.InvalidArguments, Texts.T("The options {0} and {1} cannot go together.", "--baseline", "--no-baseline"));

        var target = Path.GetFullPath(path ?? Environment.CurrentDirectory);
        if (File.Exists(target) && target.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            return await ExtensionCheck.RunAsync(target, output, error, baseline, cancellationToken);

        var project = FindProject(target);
        output.WriteLine(Texts.T("Checking {0}…", Path.GetRelativePath(Environment.CurrentDirectory, project)));
        if (build)
        {
            var result = await DotnetProcess.RunAsync(["build", project, "-c", configuration, "-nologo"], CliErrors.CheckFailed, cancellationToken);
            if (result.ExitCode != 0)
            {
                error.WriteLine(result.Combined);
                throw new CliException(CliErrors.CheckFailed, Texts.T("The build failed: fix the errors above and run the check again."));
            }
        }
        var assembly = await OutputAssemblyAsync(project, configuration, cancellationToken);
        if (!File.Exists(assembly))
            throw new CliException(CliErrors.CheckFailed, Texts.T("The assembly {0} does not exist: build the extension first.", assembly));
        return await ExtensionCheck.RunAsync(assembly, output, error, baseline, cancellationToken);
    }

    /// <summary>
    /// The extension project at <paramref name="path"/>: the <c>.csproj</c> itself, the only project in the folder, or the
    /// only extension project (references <c>DotFoundry.Sdk</c>, not <c>DotFoundry.Testing</c>) in it or its subfolders.
    /// </summary>
    public static string FindProject(string path)
    {
        if (File.Exists(path))
        {
            if (path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                return path;
            throw new CliException(CliErrors.CheckFailed, Texts.T("{0} is neither a folder, a .csproj nor a .dll.", path));
        }
        if (!Directory.Exists(path))
            throw new CliException(CliErrors.CheckFailed, Texts.T("{0} does not exist.", path));

        var here = Directory.GetFiles(path, "*.csproj");
        if (here.Length == 1)
            return here[0];
        var candidates = (here.Length > 0 ? here : Directory.EnumerateDirectories(path).SelectMany(d => Directory.GetFiles(d, "*.csproj")))
            .Where(IsExtensionProject)
            .Order(StringComparer.Ordinal)
            .ToList();
        return candidates.Count switch
        {
            1 => candidates[0],
            0 => throw new CliException(CliErrors.CheckFailed, Texts.T("There is no extension project in {0}: pass the folder or .csproj of the extension.", path)),
            _ => throw new CliException(CliErrors.CheckFailed, Texts.T("{0} has more than one extension project ({1}): pass the one to check.", path,
                string.Join(", ", candidates.Select(c => Path.GetRelativePath(path, c))))),
        };
    }

    private static bool IsExtensionProject(string project)
    {
        var text = File.ReadAllText(project);
        return text.Contains("DotFoundry.Sdk", StringComparison.OrdinalIgnoreCase) && !text.Contains("DotFoundry.Testing", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string> OutputAssemblyAsync(string project, string configuration, CancellationToken cancellationToken)
    {
        var result = await DotnetProcess.RunAsync(["msbuild", project, "-nologo", "-getProperty:TargetPath", $"-property:Configuration={configuration}"],
            CliErrors.CheckFailed, cancellationToken);
        var targetPath = result.Output.Trim();
        if (result.ExitCode != 0 || targetPath.Length == 0)
            throw new CliException(CliErrors.CheckFailed, Texts.T("Could not find the assembly that {0} builds (a project with a single target framework is expected).",
                Path.GetFileName(project)) + (result.ExitCode != 0 ? Environment.NewLine + result.Combined : ""));
        return targetPath;
    }
}
