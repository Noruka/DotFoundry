using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Licensing;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Licensing;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Security.Services;

/// <summary>
/// <see cref="IPermissions"/> de quien actúa en este ámbito: traduce la clase de la tabla o de la página a su nombre en
/// los conjuntos de permisos (<c>esquema.tabla</c>, nombre del tipo de la página) y pregunta a los permisos efectivos
/// de sus roles. Un proceso del sistema (sin identidad) lo puede todo; un
/// visitante sin sesión, lo del rol <c>Anonymous</c>. Con licenciamiento (24/11/2026), la licencia de la extensión dueña
/// de la tabla, la página o el informe recorta lo que dan los roles: sin licencia usable solo se lee y sin asiento no se
/// ve nada; y quien no pertenece a la organización del entorno no puede nada en él. Con el centro de administración
/// (26/11/2026), una persona tiene en un entorno sus roles de la plataforma más los que le asignaron en su organización o en
/// ese entorno (<see cref="RoleAssignments"/>); en el centro, quien entra lo puede todo y los orígenes filtran lo que ve.
/// Las páginas del centro solo se abren en el centro y las demás solo en los entornos (<see cref="AdminCenter.Fits"/>).
/// </summary>
public sealed class PrincipalPermissions(ICurrentUser user, PermissionCache cache, IMetadataModelProvider models,
    IEntitlements? entitlements = null, IEnvironmentMembership? membership = null, EnvironmentAccessor? session = null,
    RoleAssignments? assignments = null, IAdminCenterAccess? center = null) : IPermissions
{
    private EffectivePermissions? _effective;
    private System.Security.Claims.ClaimsPrincipal? _for;
    private int _version;
    private bool _resolved;

    /// <summary>Permisos fijos (sin usuario ni caché), para pruebas y herramientas.</summary>
    public static PrincipalPermissions For(EffectivePermissions effective, IMetadataModelProvider models)
        => new(null!, null!, models) { _effective = effective };

    /// <summary>Permisos fijos de una identidad concreta (una incrustada, por ejemplo), para pruebas.</summary>
    public static PrincipalPermissions For(EffectivePermissions effective, IMetadataModelProvider models, ICurrentUser user)
        => new(user, null!, models) { _effective = effective, _for = user.Principal };

    /// <summary>Permisos fijos de una identidad con licencias (24/11/2026), para pruebas.</summary>
    public static PrincipalPermissions For(EffectivePermissions effective, IMetadataModelProvider models, ICurrentUser user, IEntitlements entitlements)
        => new(user, null!, models, entitlements) { _effective = effective, _for = user.Principal };

    /// <summary>
    /// Una persona con sesión, por sus roles y el conjunto LOGIN; un cliente de la API, solo por sus roles; un proceso del
    /// sistema, todo; un visitante sin sesión (una página pública), lo del rol del sistema <see cref="SecurityDefaults.AnonymousRole"/>.
    /// </summary>
    private EffectivePermissions Effective
    {
        get
        {
            // La identidad puede cambiar en un circuito: la de un enlace incrustado se fija al canjearlo.
            if (user is not null && !ReferenceEquals(_for, user.Principal))
            {
                _for = user.Principal;
                _effective = null;
            }
            // Un circuito vive horas: un cambio de conjuntos o de roles le llega al momento (03/12/2026, auditoría S-03).
            if (cache is not null && _version != cache.Version)
            {
                _version = cache.Version;
                if (_resolved) _effective = null;
            }
            if (_effective is null)
            {
                _effective = Resolve();
                _resolved = true;
            }
            return _effective;
        }
    }

    /// <summary>Un circuito incrustado solo lee (13/11/2026), aunque los roles de su cliente den más.</summary>
    private bool ReadOnly => user is not null && EmbeddedPrincipal.IsEmbedded(user.Principal);

    private EffectivePermissions Resolve()
    {
        var principal = user.Principal;
        if (principal.Identity?.IsAuthenticated != true)
            return principal.Identity?.AuthenticationType == SystemUser.AuthenticationType ? EffectivePermissions.Super : cache.For([SecurityDefaults.AnonymousRole]);
        if (session is not null && membership?.IsMember(principal, session.Current) == false)
            return EffectivePermissions.None;
        if (principal.HasClaim(c => c.Type == SecurityDefaults.ClientIdClaim))
            return cache.For(user.Roles);
        // En el centro de administración las tablas son virtuales y cada origen filtra por organización: quien entra, todo.
        if (session?.Current.IsControlPlane == true && center is not null)
            return center.Scope(user).IsAllowed ? EffectivePermissions.Super : cache.ForSignedIn([]);
        return cache.ForSignedIn(RolesHere());
    }

    /// <summary>Los roles de la plataforma más los asignados en la organización o en el entorno de la sesión.</summary>
    private IReadOnlyCollection<string> RolesHere()
    {
        if (assignments is null || session is null || session.Current.IsControlPlane || user.UserId == Guid.Empty)
            return user.Roles;
        var scoped = assignments.RolesIn(user.UserId, session.Current.CustomerCode, session.Current.Name);
        return scoped.Count == 0 ? user.Roles : [.. user.Roles.Union(scoped, StringComparer.Ordinal)];
    }

    public bool IsSuper => !ReadOnly && Effective.IsSuper;

    public bool Can(Type entityType, TablePermission permission)
    {
        if (permission == TablePermission.None) return true;
        // Una consulta (03/12/2026) se lee si se pueden leer todas sus tablas origen, y nada más.
        if (models.Current.FindTable(entityType) is { Query: { } query })
            return permission == TablePermission.Read && query.Sources.All(source => Can(source.ClrType, TablePermission.Read));
        return (!ReadOnly || permission == TablePermission.Read) && Effective.Can(TableName(entityType), permission)
            && Licensed(models.Current.FindTable(entityType)?.Extension, permission);
    }

    /// <summary>Lo indirecto (03/12/2026): solo cuenta en el código que lo declara; un lector incrustado no tiene.</summary>
    public TablePermission Indirect(Type entityType)
    {
        if (ReadOnly) return TablePermission.None;
        var indirect = Effective.Indirect(TableName(entityType));
        foreach (var permission in new[] { TablePermission.Read, TablePermission.Insert, TablePermission.Modify, TablePermission.Delete })
            if (indirect.HasFlag(permission) && !Licensed(models.Current.FindTable(entityType)?.Extension, permission))
                indirect &= ~permission;
        return indirect;
    }

    public bool CanRun(Type pageType) => AdminCenter.Fits(pageType, session?.Current) && Effective.CanRun(PageName(pageType))
        && Licensed(models.Current.FindPage(PageName(pageType))?.Extension, TablePermission.Read);

    /// <summary>Ejecutar un informe: una entrada de tipo informe con su nombre o <c>*</c> (13/11/2026).</summary>
    public bool CanRunReport(Type reportType) => Effective.CanRunReport(reportType.FullName!) && Licensed(models.Current.FindReport(reportType)?.Extension, TablePermission.Read);

    /// <summary>Ejecutar una página por su nombre (el nombre completo del tipo), para reglas escritas como texto.</summary>
    public bool CanRunPage(string pageName) => (models.Current.FindPage(pageName) is not { } page || AdminCenter.Fits(page.ClrType, session?.Current))
        && Effective.CanRun(pageName) && Licensed(models.Current.FindPage(pageName)?.Extension, TablePermission.Read);

    /// <summary>Permisos sobre una tabla por su nombre físico (<c>esquema.tabla</c>), para reglas escritas como texto.</summary>
    public bool CanTable(string tableName, TablePermission permission) => permission == TablePermission.None || (!ReadOnly || permission == TablePermission.Read) && Effective.Can(tableName, permission)
        && Licensed(models.Current.Tables.FirstOrDefault(t => TableName(t) == tableName)?.Extension, permission);

    /// <summary>
    /// La licencia de la extensión de una acción o de una página (24/11/2026); null si no hay licenciamiento o actúa un
    /// proceso del sistema, que no lo necesita (sincronizar, copiar empresa, el periodo de gracia).
    /// </summary>
    public ExtensionLicense? LicenseOf(ExtensionMetadata? extension)
        => entitlements is { IsEnabled: true } && extension is not null && user is not null
            && user.Principal.Identity?.AuthenticationType != SystemUser.AuthenticationType
                ? entitlements.Of(extension.Id)
                : null;

    /// <summary>Si quien actúa no pertenece a la organización del entorno (DF0330).</summary>
    private bool NotMember => user?.Principal.Identity?.IsAuthenticated == true && session is not null && membership?.IsMember(user.Principal, session.Current) == false;

    /// <summary>El motivo de licencia por el que algo de la extensión no se deja hacer, o null.</summary>
    private string? LicenseDenial(ExtensionMetadata? extension)
        => LicenseOf(extension) is { } license ? LicensingErrors.Explain(license, extension!.Name) : null;

    /// <summary>Sin asiento, nada; sin licencia usable, solo leer.</summary>
    private bool Licensed(ExtensionMetadata? extension, TablePermission permission)
        => LicenseOf(extension) is not { } license || license.HasSeat && (license.IsUsable || (permission & ~TablePermission.Read) == TablePermission.None);

    public void Require(Type entityType, TablePermission permission)
    {
        if (!Can(entityType, permission) && LicenseDenial(models.Current.FindTable(entityType)?.Extension) is { } licensing)
            throw new PermissionDeniedException(licensing);
        if (!Can(entityType, permission))
            throw new PermissionDeniedException(T("You do not have {0} permission on table '{1}'.", Describe(permission), Caption(entityType)));
    }

    public void RequireRun(Type pageType)
    {
        if (!CanRun(pageType) && NotMember)
            throw new PermissionDeniedException(T("You are not a member of the organization of this environment. ({0})", LicensingErrors.NotMember));
        if (!CanRun(pageType) && LicenseDenial(models.Current.FindPage(PageName(pageType))?.Extension) is { } licensing)
            throw new PermissionDeniedException(licensing);
        if (!CanRun(pageType))
            throw new PermissionDeniedException(T("You do not have permission to open page '{0}'.", models.Current.FindPage(pageType.FullName!)?.Caption ?? pageType.Name));
    }

    /// <summary>Nombre de una tabla en los conjuntos de permisos: <c>esquema.tabla</c>.</summary>
    public static string TableName(TableMetadata table) => $"{table.Schema}.{table.Name}";

    /// <summary>Nombre de una página en los conjuntos de permisos: el nombre completo de su tipo.</summary>
    public static string PageName(PageMetadata page) => page.Name;

    private string TableName(Type entityType) => models.Current.FindTable(entityType) is { } table ? TableName(table) : entityType.FullName!;

    private static string PageName(Type pageType) => pageType.FullName!;

    private string Caption(Type entityType) => models.Current.FindTable(entityType)?.Caption ?? entityType.Name;

    private static string Describe(TablePermission permission) => string.Join(", ", Enum.GetValues<TablePermission>()
        .Where(p => p is not (TablePermission.None or TablePermission.All) && permission.HasFlag(p))
        .Select(p => T(p.ToString().ToLowerInvariant())));
}
