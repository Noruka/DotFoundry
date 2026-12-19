namespace DotFoundry.Cli;

/// <summary>
/// Tool error codes (<c>DF0340</c>–<c>DF0349</c>, <c>DF0439</c> for <c>debug</c>, <c>DF0522</c>–<c>DF0524</c> for <c>publish</c>). The metadata compiler does not produce them: they are written to the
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

    /// <summary><c>publish</c>: no target or token, the project cannot be packed, or the sandbox cannot be reached or refuses the token or the package.</summary>
    public const string PublishFailed = "DF0522";

    /// <summary><c>publish</c>: the sandbox validated the package and did not install it (invalid, failed, or waiting for consent to its libraries).</summary>
    public const string PackageRejected = "DF0523";

    /// <summary><c>new</c>: the development instance is not an http(s) address, or the sandbox is not <c>organization/environment</c>.</summary>
    public const string InvalidTarget = "DF0524";
}

/// <summary>A wizard error with its <c>DF</c> code.</summary>
public class CliException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
