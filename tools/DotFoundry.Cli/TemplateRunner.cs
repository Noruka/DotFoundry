using System.Xml.Linq;

namespace DotFoundry.Cli;

/// <summary>
/// Creates the extension from the <c>dotfoundry-extension</c> template shipped with the tool. The template is installed in
/// a private, temporary template store (<c>dotnet new --debug:custom-hive</c>), so the user's template list is untouched
/// and there is no clash with an installed <c>DotFoundry.Templates</c> of another version.
/// </summary>
public static class TemplateRunner
{
    public const string ShortName = "dotfoundry-extension";

    /// <summary>The template folder copied with the tool.</summary>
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
                "--devUrl", options.DevUrl!,
                "--devEnvironment", options.DevEnvironment!,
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
    /// Writes a <c>nuget.config</c> in the extension folder that adds the DotFoundry package source (a folder with the
    /// <c>.nupkg</c> files or a feed) to the usual ones, like the guide's <c>dotnet nuget add source</c>.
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
        var result = await DotnetProcess.RunAsync(arguments, CliErrors.TemplateFailed, cancellationToken);
        if (result.ExitCode != 0)
            throw new CliException(CliErrors.TemplateFailed,
                Texts.T("dotnet new failed (exit code {0}):", result.ExitCode) + Environment.NewLine + result.Combined);
    }
}
