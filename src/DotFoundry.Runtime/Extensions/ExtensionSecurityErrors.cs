namespace DotFoundry.Runtime.Extensions;

/// <summary>
/// Error codes for extension code isolation (range <c>DF0120</c>–<c>DF0129</c>).
/// </summary>
#if DOTFOUNDRY_LINKED
internal
#else
public
#endif
static class ExtensionSecurityErrors
{
    /// <summary>Uploading, validating, installing, updating, uninstalling or deleting packages is restricted to the super administrator.</summary>
    public const string AdministratorsOnly = "DF0120";

    /// <summary>The package uses an API an extension cannot use (direct database access, files, processes, private reflection…).</summary>
    public const string ForbiddenApi = "DF0121";

    /// <summary>The package calls a type or member that does not exist in what is installed (an incompatible change in the base extension or the SDK).</summary>
    public const string BrokenReference = "DF0122";

    /// <summary>Extension code requests an internal platform service.</summary>
    public const string HostServiceNotAllowed = "DF0123";

    /// <summary>The platform connects to PostgreSQL as a superuser, which can bypass the per-environment database roles.</summary>
    public const string SuperuserConnection = "DF0125";

    /// <summary>Packages are never uploaded, installed or loaded in the control plane.</summary>
    public const string ControlPlanePackage = "DF0128";

    /// <summary>An environment's own database role could not be created or applied; it keeps the platform connection until the next start.</summary>
    public const string EnvironmentRoleFailed = "DF0129";

    /// <summary>A library the package bundles uses APIs outside the allow-list: it waits for platform staff to consent for that package version.</summary>
    public const string LibraryConsentRequired = "DF0410";

    /// <summary>An entry of <c>DotFoundry:Extensions:AllowedApis</c> cannot be read.</summary>
    public const string InvalidAllowedApi = "DF0411";

    /// <summary>The instance runs with <c>DotFoundry:Extensions:Unrestricted</c>: API findings are only warnings (logged at startup).</summary>
    public const string UnrestrictedMode = "DF0412";
}
