namespace DotFoundry.Cli;

/// <summary>
/// Tool error codes (<c>DF0340</c>–<c>DF0349</c>, and <c>DF0439</c> for <c>debug</c>). The metadata compiler does not produce them: they are written to the
/// console as <c>error DF0340: …</c> and the command exits with code 1 (2 for malformed arguments).
/// </summary>
public static class CliErrors
{
    /// <summary>The project name is not a valid C# namespace (<c>Contoso.Sales</c>).</summary>
    public const string InvalidName = "DF0340";

    /// <summary>The extension id is not valid as a package and schema id, or belongs to the platform (<c>dotfoundry.*</c>).</summary>
    public const string InvalidId = "DF0341";

    /// <summary>The version is not <c>major.minor.patch</c> (with an optional fourth number).</summary>
    public const string InvalidVersion = "DF0342";

    /// <summary>The destination folder exists and is not empty.</summary>
    public const string OutputNotEmpty = "DF0343";

    /// <summary>The template is missing next to the tool, or <c>dotnet new</c> failed.</summary>
    public const string TemplateFailed = "DF0344";

    /// <summary>The package source is neither an http(s) URL nor an existing folder.</summary>
    public const string InvalidSource = "DF0345";

    /// <summary>Non-interactive mode (<c>--yes</c> or redirected input) and no name was given.</summary>
    public const string MissingName = "DF0346";

    /// <summary>An unknown option, an option without its value, or a value that is not <c>true</c>/<c>false</c>.</summary>
    public const string InvalidArguments = "DF0347";

    /// <summary><c>check</c>: no extension project found, the build failed, or the assembly does not exist, cannot be loaded or is not an extension.</summary>
    public const string CheckFailed = "DF0348";

    /// <summary><c>symbols</c>: no API client, the instance cannot be reached, it rejects the client, or the folder does not exist.</summary>
    public const string SymbolsFailed = "DF0349";

    /// <summary><c>debug</c>: the snapshot does not exist, cannot be read or is a format this version does not know.</summary>
    public const string DebugFailed = "DF0439";
}

/// <summary>A wizard error with its <c>DF</c> code.</summary>
public sealed class CliException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
