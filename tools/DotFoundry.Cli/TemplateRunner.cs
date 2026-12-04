using System.Diagnostics;
using System.Xml.Linq;

namespace DotFoundry.Cli;

/// <summary>
/// Crea la extensión con la plantilla <c>dotfoundry-extension</c> que va junto a la herramienta. La plantilla se registra en
/// un almacén de plantillas propio y temporal (<c>--debug:custom-hive</c> de <c>dotnet new</c>), así no se toca la lista
/// de plantillas de la persona ni choca con un <c>DotFoundry.Templates</c> de otra versión que ya tenga instalado.
/// </summary>
public static class TemplateRunner
{
    public const string ShortName = "dotfoundry-extension";

    /// <summary>La carpeta de la plantilla que se copia con la herramienta.</summary>
    public static string BundledTemplate => Path.Combine(AppContext.BaseDirectory, "templates", "DotFoundry.Extension");

    public static async Task CreateAsync(NewExtensionOptions options, CancellationToken cancellationToken = default)
    {
        var template = Path.GetFullPath(options.Template ?? BundledTemplate);
        if (!File.Exists(Path.Combine(template, ".template.config", "template.json")))
            throw new CliException(CliErrors.TemplateFailed, Texts.T("The extension template is not next to the tool ({0}).", template));

        var hive = Path.Combine(Path.GetTempPath(), "dotfoundry-cli-" + Guid.NewGuid().ToString("N"));
        try
        {
            await DotnetAsync(["new", "install", template, "--debug:custom-hive", hive], cancellationToken);
            await DotnetAsync(
            [
                "new", ShortName, "--debug:custom-hive", hive,
                "--name", options.Name!,
                "--output", Path.GetFullPath(options.Output!),
                "--id", options.Id!,
                "--displayName", options.DisplayName!,
                "--publisher", options.Publisher!,
                "--extensionVersion", options.Version!,
                "--description", options.Description!,
                "--dotfoundryVersion", options.DotFoundryVersion!,
                "--sample", options.Sample!.Value ? "true" : "false",
                "--tests", options.Tests!.Value ? "true" : "false",
            ], cancellationToken);
        }
        finally
        {
            try { Directory.Delete(hive, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        if (options.Source is { Length: > 0 } source)
            WriteNuGetConfig(Path.GetFullPath(options.Output!), source);
    }

    /// <summary>
    /// Un <c>nuget.config</c> en la carpeta de la extensión que añade el origen de los paquetes de DotFoundry (una carpeta
    /// con los <c>.nupkg</c> o un feed) a los de siempre, como el <c>dotnet nuget add source</c> de la guía.
    /// </summary>
    public static void WriteNuGetConfig(string folder, string source)
    {
        var document = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("configuration",
                new XElement("packageSources",
                    new XElement("add", new XAttribute("key", "dotfoundry"), new XAttribute("value", source)))));
        using var writer = File.CreateText(Path.Combine(folder, "nuget.config"));
        document.Save(writer);
    }

    private static async Task DotnetAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        // Como herramienta de dotnet, DOTNET_HOST_PATH es el dotnet que la está ejecutando.
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host) ? host : "dotnet";
        var start = new ProcessStartInfo(dotnet)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new CliException(CliErrors.TemplateFailed, Texts.T("Could not run dotnet: {0}", dotnet));
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new CliException(CliErrors.TemplateFailed, Texts.T("Could not run dotnet: {0}", ex.Message));
        }
        using (process)
        {
            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            if (process.ExitCode != 0)
                throw new CliException(CliErrors.TemplateFailed,
                    Texts.T("dotnet new failed (exit code {0}):", process.ExitCode) + Environment.NewLine + (await stdout + await stderr).Trim());
        }
    }
}
