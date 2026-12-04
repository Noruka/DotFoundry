namespace DotFoundry.Runtime.Extensions;

/// <summary>
/// Códigos del aislamiento del código de las extensiones (03/12/2026, tramo <c>DF0120</c>–<c>DF0129</c>, auditoría de
/// seguridad S-01 y S-14 e informe de solidez, hallazgos 5 a 7).
/// </summary>
public static class ExtensionSecurityErrors
{
    /// <summary>Subir, validar, instalar, actualizar, desinstalar o borrar paquetes es solo del superadministrador.</summary>
    public const string AdministratorsOnly = "DF0120";

    /// <summary>El paquete usa una API que una extensión no puede usar (base de datos directa, archivos, procesos, reflexión privada…).</summary>
    public const string ForbiddenApi = "DF0121";

    /// <summary>El paquete llama a un tipo o miembro que no existe en lo instalado (un cambio incompatible de la extensión base o del SDK).</summary>
    public const string BrokenReference = "DF0122";

    /// <summary>El código de una extensión pide un servicio interno de la plataforma.</summary>
    public const string HostServiceNotAllowed = "DF0123";
}
