namespace DotFoundry.Runtime.Extensions;

/// <summary>
/// Error codes for extension code isolation (range <c>DF0120</c>–<c>DF0129</c>).
/// </summary>
public static class ExtensionSecurityErrors
{
    /// <summary>Uploading, validating, installing, updating, uninstalling or deleting packages is restricted to the super administrator.</summary>
    public const string AdministratorsOnly = "DF0120";

    /// <summary>The package uses an API an extension cannot use (direct database access, files, processes, private reflection…).</summary>
    public const string ForbiddenApi = "DF0121";

    /// <summary>The package calls a type or member that does not exist in what is installed (an incompatible change in the base extension or the SDK).</summary>
    public const string BrokenReference = "DF0122";

    /// <summary>Extension code requests an internal platform service.</summary>
    public const string HostServiceNotAllowed = "DF0123";
}
