using System.Reflection;

namespace DotFoundry.Cli;

/// <summary>The <c>dotnet dotfoundry</c> commands: <c>new</c> (the wizard), <c>check</c>, <c>publish</c>, <c>symbols</c>, <c>debug</c>, <c>--help</c> and <c>--version</c>.</summary>
public static class DotFoundryCli
{
    /// <summary>The tool version, which matches the DotFoundry packages it ships with (<c>DotFoundryVersion</c>).</summary>
    public static string Version
    {
        get
        {
            var version = typeof(DotFoundryCli).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.1.1";
            return version.Split('+')[0];
        }
    }

    /// <summary>Runs the command. Returns 0 on success, 1 on failure or cancellation, and 2 for invalid arguments.</summary>
    public static async Task<int> RunAsync(string[] args, TextReader input, TextWriter output, TextWriter error, bool interactive,
        CancellationToken cancellationToken = default)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Usage(output);
            return args.Length == 0 ? 2 : 0;
        }
        if (args[0] is "--version")
        {
            output.WriteLine(Version);
            return 0;
        }
        if (args[0] == "check")
        {
            if (args.Skip(1).Any(a => a is "-h" or "--help"))
            {
                CheckCommand.Usage(output);
                return 0;
            }
            try
            {
                return await CheckCommand.RunAsync(args[1..], output, error, cancellationToken);
            }
            catch (CliException ex)
            {
                error.WriteLine($"error {ex.Code}: {ex.Message}");
                return ex.Code == CliErrors.InvalidArguments ? 2 : 1;
            }
        }
        if (args[0] == "symbols")
        {
            if (args.Skip(1).Any(a => a is "-h" or "--help"))
            {
                SymbolsCommand.Usage(output);
                return 0;
            }
            try
            {
                return await SymbolsCommand.RunAsync(args[1..], output, error, Environment.GetEnvironmentVariable, cancellationToken: cancellationToken);
            }
            catch (CliException ex)
            {
                error.WriteLine($"error {ex.Code}: {ex.Message}");
                return ex.Code == CliErrors.InvalidArguments ? 2 : 1;
            }
        }
        if (args[0] == "debug")
        {
            if (args.Skip(1).Any(a => a is "-h" or "--help"))
            {
                Debugging.DebugCommand.Usage(output);
                return 0;
            }
            try
            {
                return await Debugging.DebugCommand.RunAsync(args[1..], output, cancellationToken);
            }
            catch (CliException ex)
            {
                error.WriteLine($"error {ex.Code}: {ex.Message}");
                return ex.Code == CliErrors.InvalidArguments ? 2 : 1;
            }
        }
        if (args[0] == "publish")
        {
            if (args.Skip(1).Any(a => a is "-h" or "--help"))
            {
                PublishCommand.Usage(output);
                return 0;
            }
            try
            {
                return await PublishCommand.RunAsync(args[1..], output, error, cancellationToken: cancellationToken);
            }
            catch (CliException ex)
            {
                error.WriteLine($"error {ex.Code}: {ex.Message}");
                return ex.Code == CliErrors.InvalidArguments ? 2 : 1;
            }
        }
        if (args[0] != "new")
        {
            error.WriteLine($"error {CliErrors.InvalidArguments}: {Texts.T("Unknown command '{0}'.", args[0])}");
            Usage(error);
            return 2;
        }
        if (args.Skip(1).Any(a => a is "-h" or "--help"))
        {
            Usage(output);
            return 0;
        }

        try
        {
            var options = NewExtensionOptions.Parse(args[1..]);
            var wizard = new NewExtensionWizard(input, output, interactive && !options.Yes);
            wizard.Complete(options, Version);
            if (!wizard.Confirm(options))
            {
                output.WriteLine(Texts.T("Cancelled: nothing was created."));
                return 1;
            }

            output.WriteLine(Texts.T("Creating {0}…", options.Name!));
            await TemplateRunner.CreateAsync(options, cancellationToken);
            NextSteps(options, output);
            return 0;
        }
        catch (CliException ex)
        {
            error.WriteLine($"error {ex.Code}: {ex.Message}");
            return ex.Code == CliErrors.InvalidArguments ? 2 : 1;
        }
    }

    private static void NextSteps(NewExtensionOptions options, TextWriter output)
    {
        var folder = Path.GetFullPath(options.Output!);
        output.WriteLine(Texts.T("Created {0} in {1}.", options.Id!, folder));
        output.WriteLine();
        output.WriteLine(Texts.T("Next steps:"));
        var steps = new List<(string Command, string Comment)>
        {
            ($"cd {Path.GetRelativePath(Environment.CurrentDirectory, folder)}", ""),
            ("dotnet build", Texts.T("build the extension (also leaves the .nupkg in bin/Debug)")),
        };
        if (options.Tests == true)
            steps.Add(($"dotnet test --project {options.Name}.Tests", Texts.T("run the tests (with DOTFOUNDRY_TEST_PG, also the database ones)")));
        steps.Add(("dotnet dotfoundry publish", Texts.T("pack and install it in {0} ({1}); F5 in VS Code also debugs it", options.DevEnvironment!, options.DevUrl!)));
        steps.Add(("dotnet pack -c Release", $"bin/Release/{options.Id}.{options.Version}.nupkg, {Texts.T("the package to upload in Extensions")}"));
        var width = steps.Max(s => s.Command.Length) + 2;
        foreach (var (command, comment) in steps)
            output.WriteLine(comment.Length == 0 ? $"  {command}" : $"  {command.PadRight(width)}# {comment}");
    }

    private static void Usage(TextWriter output)
    {
        output.WriteLine($"dotnet dotfoundry {Version}");
        output.WriteLine();
        output.WriteLine("Usage: dotnet dotfoundry new [name] [options]");
        output.WriteLine("       dotnet dotfoundry check [folder|.csproj|.dll]          (builds, compiles its model and compares it with the last version: see check --help)");
        output.WriteLine("       dotnet dotfoundry publish [target]                     (checks, uploads and installs in a sandbox: see publish --help)");
        output.WriteLine("       dotnet dotfoundry symbols <environment address>        (restores what an environment runs: see symbols --help)");
        output.WriteLine("       dotnet dotfoundry debug <file.dfsnap>                  (prints a debug snapshot; VS Code replays it: see debug --help)");
        output.WriteLine();
        output.WriteLine("Asks for what is missing; with --yes (or redirected input) it uses the defaults.");
        output.WriteLine();
        output.WriteLine("Options:");
        output.WriteLine("  -n, --name <name>              Project name and namespace (Contoso.Sales).");
        output.WriteLine("  --display-name <text>          Display name. Default: the name.");
        output.WriteLine("  --id <id>                      Extension and package id. Default: the name in lowercase.");
        output.WriteLine("  --publisher <text>             Publisher (package authors). Default: first part of the name.");
        output.WriteLine("  --version <x.y.z>              Extension version. Default: 1.0.0.");
        output.WriteLine("  --description <text>           Package description.");
        output.WriteLine("  --sample [true|false]          Sample tables and pages. Default: true. --no-sample: empty extension.");
        output.WriteLine("  --tests [true|false]           Test project with DotFoundry.Testing. Default: true. --no-tests.");
        output.WriteLine("  -o, --output <folder>          Destination folder. Default: ./<name>.");
        output.WriteLine("  --source <folder|url>          Where the DotFoundry packages are; writes a nuget.config.");
        output.WriteLine($"  --dotfoundry-version <x.y.z>   DotFoundry.Sdk version to reference. Default: {Version}.");
        output.WriteLine($"  --dev-url <address>            Instance dotnet dotfoundry publish installs into. Default: {ExtensionNames.DefaultDevUrl}.");
        output.WriteLine($"  --dev-environment <org/env>    Sandbox dotnet dotfoundry publish installs into. Default: {ExtensionNames.DefaultDevEnvironment}.");
        output.WriteLine("  -y, --yes                      Do not ask: use the defaults.");
    }
}
