using DotFoundry.Licensing;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Licensing;

/// <summary>
/// Los códigos del licenciamiento (24/11/2026, tramo <c>DF0330</c>–<c>DF0339</c>). No los produce el compilador: salen en
/// los mensajes de permisos y en el registro de la comprobación de licencias (docs/errores.md).
/// </summary>
public static class LicensingErrors
{
    /// <summary>La persona no es miembro de la organización del cliente del entorno.</summary>
    public const string NotMember = "DF0330";
    /// <summary>La extensión no tiene licencia usable en el entorno: se lee, no se cambia.</summary>
    public const string NotLicensed = "DF0331";
    /// <summary>El licenciador rechazó la comprobación (no es un fallo pasajero).</summary>
    public const string CheckRejected = "DF0332";
    /// <summary>Un token del Hub sin organización o de una organización sin cliente en la plataforma.</summary>
    public const string ForeignToken = "DF0333";
    /// <summary>La persona no ocupa asiento del producto de la extensión.</summary>
    public const string NoSeat = "DF0334";
    /// <summary>Pasaron más días de los permitidos sin una comprobación correcta.</summary>
    public const string Offline = "DF0335";
    /// <summary>El entorno está en su periodo de gracia sin licencia base.</summary>
    public const string Grace = "DF0336";
    /// <summary>Un evento de uso con un tipo mal escrito o sin el producto de su extensión delante.</summary>
    public const string UsageEventType = "DF0337";

    /// <summary>Por qué la licencia no deja hacer algo, con su código; null si la licencia lo permite.</summary>
    public static string? Explain(ExtensionLicense license, string extensionName) => license switch
    {
        { HasSeat: false } => T("You have no seat for {0} in this organization. Ask an administrator of the organization to assign you one. ({1})", extensionName, NoSeat),
        { IsUsable: true } => null,
        { Status: LicenseStatus.Unlicensed, Offline: true } => T("The licenses of {0} could not be checked for too long; its data can be read but not changed until the platform reaches the licensing service again. ({1})", extensionName, Offline),
        _ => T("{0} has no valid license in this environment ({1}); its data can be read but not changed. ({2})", extensionName, T(license.Status.ToString()), NotLicensed),
    };
}
