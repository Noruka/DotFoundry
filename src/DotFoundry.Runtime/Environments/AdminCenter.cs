using DotFoundry.Extensions;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Environments;

/// <summary>
/// Página del centro de administración (26/11/2026): solo se abre en <c>/admin</c>, con el runtime del plano de control, y
/// nunca dentro de un entorno; el resto de páginas, al revés. Es interno de la plataforma (no está en el SDK), así que una
/// extensión no puede añadir páginas al centro.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AdminCenterPageAttribute : Attribute;

/// <summary>Lo común del centro de administración: dónde va cada página y los errores (DF0350–DF0359).</summary>
public static class AdminCenter
{
    /// <summary>El tramo de la dirección del centro: <c>/admin/…</c>.</summary>
    public const string PathSegment = "admin";

    /// <summary>Si una página es del centro de administración.</summary>
    public static bool IsCenterPage(Type pageType) => pageType.IsDefined(typeof(AdminCenterPageAttribute), inherit: false);

    /// <summary>
    /// Si la página se abre donde está la sesión: las del centro solo en el plano de control y las demás solo en los
    /// entornos de cliente.
    /// </summary>
    public static bool Fits(Type pageType, EnvironmentRuntime? environment)
        => environment is null || IsCenterPage(pageType) == environment.IsControlPlane;

    /// <summary>Lo que administra quien actúa, sin esperar (las implementaciones responden en el momento).</summary>
    public static AdminCenterScope Scope(this IAdminCenterAccess access, ICurrentUser user)
    {
        var scope = access.ScopeAsync(user);
        return scope.IsCompleted ? scope.Result : scope.AsTask().GetAwaiter().GetResult();
    }

    /// <summary>Lanza si quien actúa no administra la organización (DF0351).</summary>
    public static void Require(this AdminCenterScope scope, string? customerCode)
    {
        if (!scope.IsAllowed)
            throw new PermissionDeniedException(T("You do not have access to the admin center. ({0})", AdminCenterErrors.NoAccess));
        if (!scope.Covers(customerCode))
            throw new PermissionDeniedException(T("You do not manage organization '{0}'. ({1})", customerCode ?? "", AdminCenterErrors.NotYourOrganization));
    }

    /// <summary>Lanza si quien actúa no es personal de la plataforma (DF0351): crear o borrar organizaciones, por ejemplo.</summary>
    public static void RequireStaff(this AdminCenterScope scope)
    {
        if (!scope.IsStaff)
            throw new PermissionDeniedException(T("Only platform staff (super administrators and technicians) can do this. ({0})", AdminCenterErrors.NotYourOrganization));
    }
}

/// <summary>Códigos de error del centro de administración (26/11/2026). No son del compilador de metadatos.</summary>
public static class AdminCenterErrors
{
    /// <summary>Sin acceso al centro de administración.</summary>
    public const string NoAccess = "DF0350";

    /// <summary>La organización no es de quien actúa, o la operación es solo del personal de la plataforma.</summary>
    public const string NotYourOrganization = "DF0351";

    /// <summary>Solo el superadministrador gestiona superadministradores y técnicos.</summary>
    public const string StaffOnlyBySuper = "DF0352";

    /// <summary>La organización se quedaría sin propietario.</summary>
    public const string LastOwner = "DF0353";

    /// <summary>
    /// Con organizaciones externas (el Hub, u Oidc con el claim de organizaciones), los miembros y las personas se gestionan
    /// en el proveedor de identidad.
    /// </summary>
    public const string ManagedByProvider = "DF0354";

    /// <summary>Un propietario no borra un entorno de producción.</summary>
    public const string ProductionDelete = "DF0355";

    /// <summary>Un rol de la plataforma (Administrator, Technician, Anonymous) no se asigna en una organización ni en un entorno.</summary>
    public const string PlatformRole = "DF0356";

    /// <summary>Un cliente de la API solo entra en los entornos de su organización.</summary>
    public const string ClientEnvironment = "DF0357";
}
