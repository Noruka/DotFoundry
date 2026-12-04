using DotFoundry.Licensing;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Licensing;

/// <summary>
/// Licensing error codes (range <c>DF0330</c>–<c>DF0339</c>). The compiler does not produce them: they appear in
/// permission messages and in the license check log (docs/errores.md).
/// </summary>
public static class LicensingErrors
{
    /// <summary>The person is not a member of the organization of the environment's customer.</summary>
    public const string NotMember = "DF0330";
    /// <summary>The extension has no usable license in the environment: data can be read but not changed.</summary>
    public const string NotLicensed = "DF0331";
    /// <summary>The license checker rejected the check (not a transient failure).</summary>
    public const string CheckRejected = "DF0332";
    /// <summary>A Hub token without an organization, or from an organization with no customer on the platform.</summary>
    public const string ForeignToken = "DF0333";
    /// <summary>The person does not hold a seat for the extension's product.</summary>
    public const string NoSeat = "DF0334";
    /// <summary>More days than allowed have passed without a successful check.</summary>
    public const string Offline = "DF0335";
    /// <summary>The environment is in its grace period without a base license.</summary>
    public const string Grace = "DF0336";
    /// <summary>A usage event with a malformed type or without its extension's product as prefix.</summary>
    public const string UsageEventType = "DF0337";

    /// <summary>Why the license does not allow something, with its code; null if the license allows it.</summary>
    public static string? Explain(ExtensionLicense license, string extensionName) => license switch
    {
        { HasSeat: false } => T("You have no seat for {0} in this organization. Ask an administrator of the organization to assign you one. ({1})", extensionName, NoSeat),
        { IsUsable: true } => null,
        { Status: LicenseStatus.Unlicensed, Offline: true } => T("The licenses of {0} could not be checked for too long; its data can be read but not changed until the platform reaches the licensing service again. ({1})", extensionName, Offline),
        _ => T("{0} has no valid license in this environment ({1}); its data can be read but not changed. ({2})", extensionName, T(license.Status.ToString()), NotLicensed),
    };
}
