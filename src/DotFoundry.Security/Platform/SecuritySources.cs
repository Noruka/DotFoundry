using System.Globalization;
using Microsoft.EntityFrameworkCore;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Platform;
using DotFoundry.Runtime.RoleCenters;
using DotFoundry.Security.Model;
using DotFoundry.Security.Services;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Security.Platform;

/// <summary>
/// Dónde y para quién trabajan las pantallas de seguridad (26/11/2026): en un entorno, para el personal de la plataforma y
/// los propietarios de su organización, con los roles y conjuntos compartidos más los de esa organización; en el centro de
/// administración, con lo que administra quien entra (<see cref="AdminCenterScope"/>).
/// </summary>
public sealed class SecurityHere(IAdminCenterAccess access, ICurrentUser user, EnvironmentAccessor session, PlatformIdentityOptions? identity = null)
{
    private AdminCenterScope? _scope;

    public AdminCenterScope Scope => _scope ??= access.Scope(user);

    /// <summary>Si la sesión está en el centro de administración.</summary>
    public bool InCenter => session.Current.IsControlPlane;

    /// <summary>Si las personas y sus organizaciones vienen del proveedor de identidad (el Hub, u Oidc con organizaciones), que manda sobre ellas.</summary>
    public bool ExternalPeople => identity?.ExternalOrganizations == true;

    /// <summary>Si se inicia sesión en un proveedor externo: no hay contraseñas locales.</summary>
    public bool ExternalSignIn => identity?.ExternalSignIn == true;

    /// <summary>La organización del entorno de la sesión; null en el centro.</summary>
    public string? Organization => InCenter ? null : session.Current.CustomerCode;

    public EnvironmentRuntime Environment => session.Current;

    /// <summary>Si quien actúa puede usar las pantallas de seguridad aquí.</summary>
    public bool CanManage => InCenter ? Scope.IsAllowed : PlatformErrors.ManagesEnvironment(access, user, session.Current);

    /// <summary>Si se ve aquí un rol o un conjunto de esa organización (null, compartido: siempre).</summary>
    public bool Sees(string? owner)
        => owner is null || (InCenter ? Scope.Covers(owner) : string.Equals(owner, Organization, StringComparison.OrdinalIgnoreCase));

    /// <summary>Lanza si quien actúa no puede cambiar algo de esa organización (lo compartido, solo el personal de la plataforma).</summary>
    public void RequireEdit(string? owner)
    {
        if (owner is null) Scope.RequireStaff();
        else Scope.Require(owner);
    }

    /// <summary>
    /// La organización de algo nuevo: la pedida, o la del entorno (o la única del propietario) si quien lo crea no es personal
    /// de la plataforma; null (compartido) solo para el personal.
    /// </summary>
    public string? OwnerForNew(string? requested)
    {
        var code = string.IsNullOrWhiteSpace(requested) ? null : requested.Trim().ToLowerInvariant();
        if (code is null && !Scope.IsStaff)
            code = Organization ?? (Scope.Organizations.Count == 1 ? Scope.Organizations.First() : null);
        if (code is null)
        {
            Scope.RequireStaff();
            return null;
        }
        Scope.Require(code);
        return code;
    }

    /// <summary>
    /// Lanza si las personas y sus organizaciones las gestiona el proveedor de identidad (el Hub, u Oidc con organizaciones):
    /// se cambian allí (DF0354).
    /// </summary>
    public void RequireLocal()
    {
        if (ExternalPeople)
            throw new PlatformException(T("People and their organizations are managed by the identity provider ({0}): change them there. ({1})",
                identity!.ProviderName, AdminCenterErrors.ManagedByProvider));
    }

    /// <summary>Lanza si se pone una contraseña con inicio de sesión externo, que no usa contraseñas locales (DF0364).</summary>
    public void RequireNoPassword(string? password)
    {
        if (ExternalSignIn && !string.IsNullOrEmpty(password))
            throw new FieldValidationException("Password", T("People sign in with {0}: there are no passwords here. ({1})", identity!.ProviderName, IdentityErrors.ExternalPasswords));
    }
}

/// <summary>Lo común de los orígenes de seguridad: el personal de la plataforma y los propietarios de la organización.</summary>
public abstract class AdministratorSource<TEntity>(SecurityHere here) : TableSource<TEntity> where TEntity : TableEntity
{
    protected SecurityHere Here => here;

    public override bool CanAccess(ICurrentUser user) => here.CanManage;

    /// <summary>Una lista de nombres para una columna de texto.</summary>
    protected static string Join(IEnumerable<string> values) => string.Join(", ", values);
}

/// <summary>
/// Los usuarios de un entorno (26/11/2026): los miembros de su organización, con su perfil aquí y los roles que tienen en el
/// entorno. Añadir uno lo hace miembro (y crea el usuario si no existe); quitarlo lo saca de la organización, no de la
/// plataforma. Con organizaciones externas (el Hub, u Oidc con claim), la lista es la del proveedor y solo cambian perfil,
/// idioma y región; con inicio de sesión externo no hay contraseñas (DF0364).
/// </summary>
public sealed class PlatformUserSource(UserService users, SecurityDbContext db, RoleCenterService roleCenters, ICurrentUser me, SecurityHere here,
    OrganizationMembers members, RoleAssignments assignments) : AdministratorSource<PlatformUser>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override async Task<IReadOnlyList<PlatformUser>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var organization = Here.Organization;
        var memberships = organization is null ? null : members.Of(organization).ToDictionary(m => m.UserId);
        var summaries = (await users.ListAsync(cancellationToken)).Where(u => memberships is null || memberships.ContainsKey(u.Id));
        var cultures = await db.Users.AsNoTracking().Select(u => new { u.Id, u.Language, u.Region }).ToDictionaryAsync(u => u.Id, cancellationToken);
        var profiles = await roleCenters.ListUserProfilesAsync(cancellationToken);
        return [.. summaries.Select(u => new PlatformUser
        {
            SystemId = u.Id, Email = u.Email, DisplayName = u.DisplayName, UserCode = u.UserCode, Locked = u.Locked,
            Roles = Join(organization is null ? u.Roles : u.Roles.Union(assignments.RolesIn(u.Id, organization, Here.Environment.Name)).Order(StringComparer.Ordinal)),
            OrganizationRole = memberships?.GetValueOrDefault(u.Id)?.Role ?? OrganizationRole.Member,
            SignsInExternally = Here.ExternalSignIn, ProfileCode = profiles.GetValueOrDefault(u.Id), Language = cultures.GetValueOrDefault(u.Id)?.Language, Region = cultures.GetValueOrDefault(u.Id)?.Region,
        })];
    }

    public override async Task<PlatformUser> InsertAsync(PlatformUser row, CancellationToken cancellationToken)
    {
        Here.RequireLocal();
        Here.RequireNoPassword(row.Password);
        var organization = Here.Organization ?? throw new PlatformException(T("Open the environment to add its users."));
        var existing = await users.FindByEmailAsync(row.Email);
        var id = existing?.Id ?? (await users.CreateAsync(row.Email, row.DisplayName, string.IsNullOrEmpty(row.Password) ? null : row.Password, [], row.UserCode)).Id;
        if (!members.IsMember(id, organization))
            await members.SaveAsync(organization, id, OrganizationRole.Member, MemberSource.Local, cancellationToken);
        row.SystemId = id;
        await ApplyAsync(row, previous: null, cancellationToken);
        return await ReloadAsync(id, cancellationToken);
    }

    public override async Task<PlatformUser> ModifyAsync(PlatformUser row, CancellationToken cancellationToken)
    {
        var previous = (await ReadAsync(TableSourceQuery.All, cancellationToken)).FirstOrDefault(u => u.SystemId == row.SystemId)
            ?? throw new PlatformException(T("The user no longer exists."));
        // El nombre, el código, la contraseña y el bloqueo son de la persona en toda la plataforma.
        if (row.DisplayName != previous.DisplayName || (row.UserCode ?? "") != (previous.UserCode ?? "") || !string.IsNullOrEmpty(row.Password) || row.Locked != previous.Locked)
        {
            Here.RequireNoPassword(row.Password);
            Here.RequireLocal();
            await RequirePersonAsync(row.SystemId);
            await users.UpdateAsync(row.SystemId, row.DisplayName, PlatformUserSource.Split(Join((await users.ListAsync(cancellationToken)).First(u => u.Id == row.SystemId).Roles)), row.UserCode ?? string.Empty);
            if (!string.IsNullOrEmpty(row.Password))
                await users.ResetPasswordAsync(row.SystemId, row.Password);
        }
        await ApplyAsync(row, previous, cancellationToken);
        return await ReloadAsync(row.SystemId, cancellationToken);
    }

    public override async Task DeleteAsync(PlatformUser row, CancellationToken cancellationToken)
    {
        Here.RequireLocal();
        if (Here.Organization is not { } organization)
        {
            Here.Scope.RequireStaff();
            await users.DeleteAsync(row.SystemId, me.UserId);
            await members.ForgetUserAsync(row.SystemId, cancellationToken);
            return;
        }
        OrganizationMemberSource.RequireAnotherOwner(members, organization, row.SystemId);
        await members.RemoveAsync(organization, row.SystemId, cancellationToken);
        await assignments.ForgetMemberAsync(row.SystemId, organization, cancellationToken);
        await roleCenters.ForgetUserAsync(row.SystemId, cancellationToken);
    }

    /// <summary>
    /// Si quien actúa puede cambiar los datos de la persona en toda la plataforma: el personal, salvo un técnico con otro
    /// miembro del personal; un propietario, solo si la persona no es de ninguna organización que no administre.
    /// </summary>
    private async Task RequirePersonAsync(Guid userId)
    {
        var scope = Here.Scope;
        var target = (await users.ListAsync()).FirstOrDefault(u => u.Id == userId);
        if (target is not null && target.Roles.Any(r => SecurityDefaults.StaffRoles.Contains(r)) && scope.Level != AdminCenterLevel.Super)
            throw new PermissionDeniedException(T("Only a super administrator manages super administrators and technicians. ({0})", AdminCenterErrors.StaffOnlyBySuper));
        if (!scope.IsStaff && members.OrganizationsOf(userId).Any(m => !scope.Covers(m.CustomerCode)))
            throw new PermissionDeniedException(T("This person also belongs to organizations you do not manage: only platform staff can change their name, code, password or lock. ({0})", AdminCenterErrors.NotYourOrganization));
    }

    /// <summary>Lo que no guarda <see cref="UserService.UpdateAsync"/>: bloqueo, idioma, región y perfil, si cambiaron.</summary>
    private async Task ApplyAsync(PlatformUser row, PlatformUser? previous, CancellationToken cancellationToken)
    {
        if (previous is not null && row.Locked != previous.Locked)
            await users.SetLockedAsync(row.SystemId, row.Locked);
        if (Blank(row.Language) != Blank(previous?.Language) || Blank(row.Region) != Blank(previous?.Region))
            await users.SetCultureAsync(row.SystemId, Blank(row.Language), Blank(row.Region));
        if (Blank(row.ProfileCode) != Blank(previous?.ProfileCode))
            await roleCenters.SetUserProfileAsync(row.SystemId, Blank(row.ProfileCode), cancellationToken);
    }

    private async Task<PlatformUser> ReloadAsync(Guid id, CancellationToken cancellationToken)
        => (await ReadAsync(TableSourceQuery.All, cancellationToken)).First(u => u.SystemId == id);

    internal static IReadOnlyList<string> Split(string names) => names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>
/// Los roles de un usuario en el entorno (26/11/2026): los asignados solo aquí y los de toda su organización. Los de la
/// plataforma (Administrator, Technician) no salen ni se asignan aquí: son del centro de administración.
/// </summary>
public sealed class PlatformUserRoleSource(RoleAssignments assignments, OrganizationMembers members, RoleService roles, SecurityHere here) : AdministratorSource<PlatformUserRole>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Delete;

    public override Task<IReadOnlyList<PlatformUserRole>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        if (Here.Organization is not { } organization)
            return Task.FromResult<IReadOnlyList<PlatformUserRole>>([]);
        var environment = Here.Environment.Name;
        IReadOnlyList<PlatformUserRole> rows =
        [
            .. assignments.All
                .Where(a => a.AppliesTo(organization, environment))
                .Where(a => !query.TryGet<Guid>(nameof(PlatformUserRole.UserId), out var userId) || a.UserId == userId)
                .Select(a => new PlatformUserRole { UserId = a.UserId, RoleName = a.RoleName, Scope = a.EnvironmentName is null ? RoleScope.Organization : RoleScope.Environment }),
        ];
        return Task.FromResult(rows);
    }

    public override async Task<PlatformUserRole> InsertAsync(PlatformUserRole row, CancellationToken cancellationToken)
    {
        var organization = Here.Organization ?? throw new PlatformException(T("Open the environment to assign its roles."));
        if (!members.IsMember(row.UserId, organization))
            throw new PlatformException(T("The user is not a member of organization '{0}'.", organization));
        var role = (await roles.ListAsync(cancellationToken)).FirstOrDefault(r => r.Name == row.RoleName)
            ?? throw new FieldValidationException(nameof(PlatformUserRole.RoleName), T("'{0}' does not exist in {1}.", row.RoleName, T("Roles")));
        if (!Here.Sees(role.CustomerCode))
            throw new PermissionDeniedException(T("The role {0} belongs to another organization. ({1})", role.Name, AdminCenterErrors.NotYourOrganization));
        await assignments.AddAsync(row.UserId, row.RoleName, organization, row.Scope == RoleScope.Environment ? Here.Environment.Name : null, cancellationToken);
        return row;
    }

    public override Task DeleteAsync(PlatformUserRole row, CancellationToken cancellationToken)
        => Here.Organization is { } organization
            ? assignments.RemoveAsync(row.UserId, row.RoleName, organization, row.Scope == RoleScope.Environment ? Here.Environment.Name : null, cancellationToken)
            : Task.CompletedTask;
}

/// <summary>Los roles: los compartidos y los de la organización (26/11/2026); lo compartido solo lo cambia el personal de la plataforma.</summary>
public sealed class PlatformRoleSource(RoleService roles, PermissionSetService sets, SecurityHere here) : AdministratorSource<PlatformRole>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override async Task<IReadOnlyList<PlatformRole>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => [.. (await roles.ListAsync(cancellationToken)).Where(r => Here.Sees(r.CustomerCode)).Select(r => new PlatformRole
        {
            Name = r.Name, Description = r.Description, IsSystem = r.IsSystem, CustomerCode = r.CustomerCode, Users = r.Users, Clients = r.Clients, PermissionSets = Join(r.PermissionSets),
        })];

    public override async Task<PlatformRole> InsertAsync(PlatformRole row, CancellationToken cancellationToken)
    {
        var owner = Here.OwnerForNew(row.CustomerCode);
        await roles.SaveAsync(null, row.Name, row.Description, [], cancellationToken, owner);
        return await ReloadAsync(row.Name.Trim(), cancellationToken);
    }

    public override async Task<PlatformRole> ModifyAsync(PlatformRole row, CancellationToken cancellationToken)
    {
        var role = await PlatformRoleSets.FindAsync(roles, row.Name, cancellationToken);
        Here.RequireEdit(role.IsSystem ? null : role.CustomerCode);
        await roles.SaveAsync(role.Id, row.Name, row.Description, await PlatformRoleSets.IdsAsync(sets, role.PermissionSets, cancellationToken), cancellationToken);
        return await ReloadAsync(row.Name, cancellationToken);
    }

    public override async Task DeleteAsync(PlatformRole row, CancellationToken cancellationToken)
    {
        var role = await PlatformRoleSets.FindAsync(roles, row.Name, cancellationToken);
        Here.RequireEdit(role.IsSystem ? null : role.CustomerCode);
        await roles.DeleteAsync(role.Id, cancellationToken);
    }

    private async Task<PlatformRole> ReloadAsync(string name, CancellationToken cancellationToken)
        => (await ReadAsync(TableSourceQuery.All, cancellationToken)).First(r => r.Name == name);
}

/// <summary>Los conjuntos de cada rol; añadir o quitar uno guarda el rol. Un rol de una organización solo lleva conjuntos compartidos o suyos.</summary>
public sealed class PlatformRolePermissionSetSource(RoleService roles, PermissionSetService sets, SecurityHere here) : AdministratorSource<PlatformRolePermissionSet>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Delete;

    public override async Task<IReadOnlyList<PlatformRolePermissionSet>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var list = (await roles.ListAsync(cancellationToken)).Where(r => Here.Sees(r.CustomerCode)).ToList();
        if (query.TryGet<string>(nameof(PlatformRolePermissionSet.RoleName), out var name))
            list = [.. list.Where(r => r.Name == name)];
        return [.. list.SelectMany(r => r.PermissionSets.Select(code => new PlatformRolePermissionSet { RoleName = r.Name, PermissionSetCode = code }))];
    }

    public override async Task<PlatformRolePermissionSet> InsertAsync(PlatformRolePermissionSet row, CancellationToken cancellationToken)
    {
        var role = await PlatformRoleSets.FindAsync(roles, row.RoleName, cancellationToken);
        Here.RequireEdit(role.IsSystem ? null : role.CustomerCode);
        var code = row.PermissionSetCode.Trim().ToUpperInvariant();
        if (role.PermissionSets.Contains(code, StringComparer.Ordinal))
            throw new PlatformException(T("The role already includes the permission set {0}.", code));
        var set = await PermissionEntries.FindAsync(sets, code, cancellationToken);
        if (set.CustomerCode is { } owner && !string.Equals(owner, role.CustomerCode, StringComparison.OrdinalIgnoreCase))
            throw new PermissionDeniedException(T("The permission set {0} belongs to another organization. ({1})", code, AdminCenterErrors.NotYourOrganization));
        await roles.SaveAsync(role.Id, role.Name, role.Description, await PlatformRoleSets.IdsAsync(sets, [.. role.PermissionSets, code], cancellationToken), cancellationToken);
        row.PermissionSetCode = code;
        return row;
    }

    public override async Task DeleteAsync(PlatformRolePermissionSet row, CancellationToken cancellationToken)
    {
        var role = await PlatformRoleSets.FindAsync(roles, row.RoleName, cancellationToken);
        Here.RequireEdit(role.IsSystem ? null : role.CustomerCode);
        await roles.SaveAsync(role.Id, role.Name, role.Description,
            await PlatformRoleSets.IdsAsync(sets, [.. role.PermissionSets.Where(c => c != row.PermissionSetCode)], cancellationToken), cancellationToken);
    }
}

internal static class PlatformRoleSets
{
    public static async Task<RoleSummary> FindAsync(RoleService roles, string name, CancellationToken cancellationToken)
        => (await roles.ListAsync(cancellationToken)).FirstOrDefault(r => r.Name == name) ?? throw new PlatformException(T("The role no longer exists."));

    /// <summary>Los ids de los conjuntos por su código; uno que no existe es un error del campo.</summary>
    public static async Task<IReadOnlyCollection<Guid>> IdsAsync(PermissionSetService sets, IEnumerable<string> codes, CancellationToken cancellationToken)
    {
        var all = (await sets.ListAsync(cancellationToken)).ToDictionary(s => s.Code, s => s.Id, StringComparer.Ordinal);
        return [.. codes.Select(code => all.TryGetValue(code, out var id) ? id
            : throw new FieldValidationException(nameof(PlatformRolePermissionSet.PermissionSetCode), T("'{0}' does not exist in {1}.", code, T("Permission sets"))))];
    }
}

/// <summary>Los conjuntos de permisos compartidos y los de la organización (los de sistema, de solo lectura).</summary>
public sealed class PlatformPermissionSetSource(PermissionSetService sets, SecurityHere here) : AdministratorSource<PlatformPermissionSet>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override async Task<IReadOnlyList<PlatformPermissionSet>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => [.. (await sets.ListAsync(cancellationToken)).Where(s => Here.Sees(s.CustomerCode))
            .Select(s => new PlatformPermissionSet { Code = s.Code, Name = s.Name, IsSystem = s.IsSystem, CustomerCode = s.CustomerCode, Entries = s.Entries.Count })];

    public override async Task<PlatformPermissionSet> InsertAsync(PlatformPermissionSet row, CancellationToken cancellationToken)
    {
        var owner = Here.OwnerForNew(row.CustomerCode);
        var saved = await sets.SaveAsync(null, row.Code, string.IsNullOrWhiteSpace(row.Name) ? row.Code : row.Name, [], cancellationToken, owner);
        return new PlatformPermissionSet { Code = saved.Code, Name = saved.Name, CustomerCode = saved.CustomerCode };
    }

    public override async Task<PlatformPermissionSet> ModifyAsync(PlatformPermissionSet row, CancellationToken cancellationToken)
    {
        var set = await PermissionEntries.FindAsync(sets, row.Code, cancellationToken);
        Here.RequireEdit(set.CustomerCode);
        await sets.SaveAsync(set.Id, set.Code, row.Name, PermissionEntries.Inputs(set.Entries), cancellationToken);
        row.CustomerCode = set.CustomerCode;
        return row;
    }

    public override async Task DeleteAsync(PlatformPermissionSet row, CancellationToken cancellationToken)
    {
        var set = await PermissionEntries.FindAsync(sets, row.Code, cancellationToken);
        Here.RequireEdit(set.CustomerCode);
        await sets.DeleteAsync(set.Id, cancellationToken);
    }
}

/// <summary>Las líneas de los conjuntos; cada cambio vuelve a guardar todas las líneas del conjunto.</summary>
public sealed class PlatformPermissionEntrySource(PermissionSetService sets, SecurityHere here) : AdministratorSource<PlatformPermissionEntry>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override async Task<IReadOnlyList<PlatformPermissionEntry>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var list = (await sets.ListAsync(cancellationToken)).Where(s => Here.Sees(s.CustomerCode)).ToList();
        if (query.TryGet<string>(nameof(PlatformPermissionEntry.SetCode), out var code))
            list = [.. list.Where(s => s.Code == code)];
        return [.. list.SelectMany(s => s.Entries.Select(e => new PlatformPermissionEntry
        {
            SetCode = s.Code, ObjectType = e.ObjectType, ObjectName = e.ObjectName, SystemSet = s.IsSystem,
            Read = e.Read, Insert = e.Insert, Modify = e.Modify, Delete = e.Delete, Execute = e.Execute, Indirect = e.Indirect,
        }))];
    }

    public override Task<PlatformPermissionEntry> InsertAsync(PlatformPermissionEntry row, CancellationToken cancellationToken)
        => SaveAsync(row, replace: false, cancellationToken);

    public override Task<PlatformPermissionEntry> ModifyAsync(PlatformPermissionEntry row, CancellationToken cancellationToken)
        => SaveAsync(row, replace: true, cancellationToken);

    public override async Task DeleteAsync(PlatformPermissionEntry row, CancellationToken cancellationToken)
    {
        var set = await PermissionEntries.FindAsync(sets, row.SetCode, cancellationToken);
        Here.RequireEdit(set.CustomerCode);
        await sets.SaveAsync(set.Id, set.Code, set.Name, PermissionEntries.Inputs(set.Entries.Where(e => !Same(e, row))), cancellationToken);
    }

    private async Task<PlatformPermissionEntry> SaveAsync(PlatformPermissionEntry row, bool replace, CancellationToken cancellationToken)
    {
        row.ObjectName = row.ObjectName.Trim();
        if (row.ObjectName.Length == 0)
            throw new FieldValidationException(nameof(PlatformPermissionEntry.ObjectName), T("{0} must have a value.", T("Object")));
        var set = await PermissionEntries.FindAsync(sets, row.SetCode, cancellationToken);
        Here.RequireEdit(set.CustomerCode);
        if (!replace && set.Entries.Any(e => Same(e, row)))
            throw new PlatformException(T("The permission set already has a line for {0}.", row.ObjectName));
        var entries = PermissionEntries.Inputs(set.Entries.Where(e => !Same(e, row))).ToList();
        entries.Add(new PermissionEntryInput(row.ObjectType, row.ObjectName, row.Read, row.Insert, row.Modify, row.Delete, row.Execute) { Indirect = row.Indirect });
        await sets.SaveAsync(set.Id, set.Code, set.Name, entries, cancellationToken);
        // Lo que guarda el servicio: en una tabla no hay «ejecutar» y en una página solo hay «ejecutar».
        var table = row.ObjectType == PermissionObjectType.Table;
        row.Read &= table; row.Insert &= table; row.Modify &= table; row.Delete &= table; row.Execute &= !table;
        if (!table) row.Indirect = TablePermission.None;
        return row;
    }

    private static bool Same(PermissionSetEntry entry, PlatformPermissionEntry row)
        => entry.ObjectType == row.ObjectType && string.Equals(entry.ObjectName, row.ObjectName, StringComparison.Ordinal);
}

internal static class PermissionEntries
{
    public static async Task<PermissionSet> FindAsync(PermissionSetService sets, string code, CancellationToken cancellationToken)
        => (await sets.ListAsync(cancellationToken)).FirstOrDefault(s => s.Code == code) ?? throw new PlatformException(T("The permission set no longer exists."));

    public static IReadOnlyList<PermissionEntryInput> Inputs(IEnumerable<PermissionSetEntry> entries)
        => [.. entries.Select(e => new PermissionEntryInput(e.ObjectType, e.ObjectName, e.Read, e.Insert, e.Modify, e.Delete, e.Execute) { Indirect = e.Indirect })];
}

/// <summary>Las tablas y páginas del modelo del entorno, con el nombre que usan los permisos, y el comodín <c>*</c>.</summary>
public sealed class PlatformObjectSource(IMetadataModelProvider models, SecurityHere here) : AdministratorSource<PlatformObject>(here)
{
    public override Task<IReadOnlyList<PlatformObject>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var model = models.Current;
        IReadOnlyList<PlatformObject> rows =
        [
            new PlatformObject { ObjectName = SecurityDefaults.AnyObject, ObjectType = PermissionObjectType.Table, Caption = T("All objects of the line's type") },
            .. model.Tables.Select(t => new PlatformObject { ObjectName = PrincipalPermissions.TableName(t), ObjectType = PermissionObjectType.Table, Caption = t.Caption, ExtensionName = t.Extension.Name }),
            .. model.Pages.Select(p => new PlatformObject { ObjectName = PrincipalPermissions.PageName(p), ObjectType = PermissionObjectType.Page, Caption = p.Caption, ExtensionName = p.Extension.Name }),
            .. model.Reports.Select(r => new PlatformObject { ObjectName = r.ClrType.FullName!, ObjectType = PermissionObjectType.Report, Caption = r.Caption, ExtensionName = r.Extension.Name }),
        ];
        return Task.FromResult<IReadOnlyList<PlatformObject>>([.. rows.DistinctBy(r => r.ObjectName)]);
    }
}

/// <summary>
/// Los clientes de la API en el centro de administración (26/11/2026): los de sus organizaciones para un propietario, todos
/// para el personal de la plataforma. Un cliente de una organización solo entra en los entornos de esa organización.
/// Crear uno devuelve su secreto en la fila (solo esa vez).
/// </summary>
public sealed class PlatformApiClientSource(ApiClientService clients, RoleService roles, SecurityHere here, EnvironmentRegistry registry) : AdministratorSource<PlatformApiClient>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override async Task<IReadOnlyList<PlatformApiClient>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => [.. (await clients.ListAsync(cancellationToken)).Where(c => Here.Scope.IsStaff || c.Organization is { } o && Here.Scope.Covers(o)).Select(c => new PlatformApiClient
        {
            SystemId = c.Id, ClientId = c.ClientId, DisplayName = c.DisplayName, Roles = Join(c.Roles), Environments = string.Join(',', c.Environments), CustomerCode = c.Organization,
        })];

    public override async Task<PlatformApiClient> InsertAsync(PlatformApiClient row, CancellationToken cancellationToken)
    {
        var organization = Here.OwnerForNew(row.CustomerCode);
        var credentials = await clients.CreateAsync(row.DisplayName, [], Environments(row.Environments, organization), cancellationToken, organization);
        var created = await ReloadAsync(credentials.Id, cancellationToken);
        created.Secret = credentials.Secret;
        return created;
    }

    public override async Task<PlatformApiClient> ModifyAsync(PlatformApiClient row, CancellationToken cancellationToken)
    {
        var current = await ReloadAsync(row.SystemId, cancellationToken);
        Here.RequireEdit(current.CustomerCode);
        var organization = Blank(row.CustomerCode);
        if (!string.Equals(organization, current.CustomerCode, StringComparison.OrdinalIgnoreCase))
            Here.RequireEdit(organization);
        await clients.UpdateAsync(row.SystemId, row.DisplayName, await ApiClientRoles.IdsAsync(roles, PlatformUserSource.Split(current.Roles), cancellationToken),
            Environments(row.Environments, organization), cancellationToken, organization, setOrganization: true);
        var saved = await ReloadAsync(row.SystemId, cancellationToken);
        // El secreto recién creado sigue a la vista mientras la ficha siga abierta.
        saved.Secret = row.Secret;
        return saved;
    }

    public override async Task DeleteAsync(PlatformApiClient row, CancellationToken cancellationToken)
    {
        Here.RequireEdit((await ReloadAsync(row.SystemId, cancellationToken)).CustomerCode);
        await clients.DeleteAsync(row.SystemId, cancellationToken);
    }

    private async Task<PlatformApiClient> ReloadAsync(Guid id, CancellationToken cancellationToken)
        => (await ReadAsync(TableSourceQuery.All, cancellationToken)).FirstOrDefault(c => c.SystemId == id) ?? throw new PlatformException(T("The client no longer exists."));

    /// <summary>Los entornos de la lista (<c>organización/entorno</c>); con organización, solo los suyos (DF0357).</summary>
    private IReadOnlyCollection<string> Environments(string? text, string? organization)
    {
        var list = (text ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var entry in list)
        {
            var parts = entry.Split('/', 2);
            var customer = parts.Length == 2 ? parts[0] : registry.Find(entry)?.CustomerCode;
            if (organization is not null && !string.Equals(customer, organization, StringComparison.OrdinalIgnoreCase))
                throw new FieldValidationException(nameof(PlatformApiClient.Environments),
                    T("'{0}' is not an environment of organization '{1}'. ({2})", entry, organization, AdminCenterErrors.ClientEnvironment));
        }
        return list;
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();
}

/// <summary>Los roles de cada cliente de la API: compartidos o de su organización; los de la plataforma, solo los asigna su personal.</summary>
public sealed class PlatformApiClientRoleSource(ApiClientService clients, RoleService roles, SecurityHere here) : AdministratorSource<PlatformApiClientRole>(here)
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Delete;

    public override async Task<IReadOnlyList<PlatformApiClientRole>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var list = (await clients.ListAsync(cancellationToken)).Where(c => Here.Scope.IsStaff || c.Organization is { } o && Here.Scope.Covers(o)).ToList();
        if (query.TryGet<Guid>(nameof(PlatformApiClientRole.ClientId), out var id))
            list = [.. list.Where(c => c.Id == id)];
        return [.. list.SelectMany(c => c.Roles.Select(role => new PlatformApiClientRole { ClientId = c.Id, RoleName = role }))];
    }

    public override async Task<PlatformApiClientRole> InsertAsync(PlatformApiClientRole row, CancellationToken cancellationToken)
    {
        var client = await FindAsync(row.ClientId, cancellationToken);
        Here.RequireEdit(client.Organization);
        if (client.Roles.Contains(row.RoleName, StringComparer.Ordinal))
            throw new PlatformException(T("The client already has the role {0}.", row.RoleName));
        if (SecurityDefaults.PlatformRoles.Contains(row.RoleName, StringComparer.OrdinalIgnoreCase) && (client.Organization is not null || !Here.Scope.IsStaff))
            throw new PermissionDeniedException(T("The role {0} belongs to the platform: it cannot be assigned in an organization or an environment. ({1})", row.RoleName, AdminCenterErrors.PlatformRole));
        var role = (await roles.ListAsync(cancellationToken)).FirstOrDefault(r => r.Name == row.RoleName);
        if (role?.CustomerCode is { } owner && !string.Equals(owner, client.Organization, StringComparison.OrdinalIgnoreCase))
            throw new PermissionDeniedException(T("The role {0} belongs to another organization. ({1})", row.RoleName, AdminCenterErrors.NotYourOrganization));
        await clients.UpdateAsync(client.Id, client.DisplayName, await ApiClientRoles.IdsAsync(roles, [.. client.Roles, row.RoleName], cancellationToken), client.Environments, cancellationToken);
        return row;
    }

    public override async Task DeleteAsync(PlatformApiClientRole row, CancellationToken cancellationToken)
    {
        var client = await FindAsync(row.ClientId, cancellationToken);
        Here.RequireEdit(client.Organization);
        await clients.UpdateAsync(client.Id, client.DisplayName, await ApiClientRoles.IdsAsync(roles, client.Roles.Where(r => r != row.RoleName), cancellationToken), client.Environments, cancellationToken);
    }

    private async Task<ApiClientSummary> FindAsync(Guid id, CancellationToken cancellationToken)
        => (await clients.ListAsync(cancellationToken)).FirstOrDefault(c => c.Id == id) ?? throw new PlatformException(T("The client no longer exists."));
}

internal static class ApiClientRoles
{
    /// <summary>Los ids de los roles por su nombre; uno que no existe es un error del campo.</summary>
    public static async Task<IReadOnlyCollection<Guid>> IdsAsync(RoleService roles, IEnumerable<string> names, CancellationToken cancellationToken)
    {
        var all = (await roles.AllAsync(cancellationToken)).ToDictionary(r => r.Name!, r => r.Id, StringComparer.Ordinal);
        return [.. names.Select(name => all.TryGetValue(name, out var id) ? id
            : throw new FieldValidationException(nameof(PlatformApiClientRole.RoleName), T("'{0}' does not exist in {1}.", name, T("Roles"))))];
    }
}

/// <summary>
/// Los miembros de las organizaciones en el centro de administración (26/11/2026). Un propietario gestiona los de las suyas;
/// el personal de la plataforma, todos. Añadir a alguien por su correo crea el usuario si no existe; hacerlo propietario
/// le da SUPER en los entornos de la organización (se le puede quitar dentro de cada uno). Siempre queda un propietario. En
/// modo Hub la lista es la del Hub y no se cambia aquí (DF0354).
/// </summary>
public sealed class OrganizationMemberSource(OrganizationMembers members, UserService users, RoleAssignments assignments, ControlPlaneService control, SecurityHere here)
    : TableSource<OrganizationMember>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override bool CanAccess(ICurrentUser user) => here.Scope.IsAllowed;

    public override async Task<IReadOnlyList<OrganizationMember>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var people = (await users.ListAsync(cancellationToken)).ToDictionary(u => u.Id);
        return [.. members.All
            .Where(m => here.Scope.Covers(m.CustomerCode))
            .Where(m => !query.TryGet<string>(nameof(OrganizationMember.CustomerCode), out var customer) || string.Equals(m.CustomerCode, customer, StringComparison.OrdinalIgnoreCase))
            .Select(m => new OrganizationMember
            {
                CustomerCode = m.CustomerCode, UserId = m.UserId, Role = m.Role, Source = m.Source, SignsInExternally = here.ExternalSignIn,
                Email = people.GetValueOrDefault(m.UserId)?.Email ?? m.UserId.ToString(), DisplayName = people.GetValueOrDefault(m.UserId)?.DisplayName ?? string.Empty,
            })];
    }

    public override async Task<OrganizationMember> InsertAsync(OrganizationMember row, CancellationToken cancellationToken)
    {
        here.RequireLocal();
        here.RequireNoPassword(row.Password);
        var organization = here.OwnerForNew(row.CustomerCode) ?? throw new FieldValidationException(nameof(OrganizationMember.CustomerCode), T("Choose the organization."));
        if (string.IsNullOrWhiteSpace(row.Email))
            throw new FieldValidationException(nameof(OrganizationMember.Email), T("{0} must have a value.", T("E-mail")));
        var user = await users.FindByEmailAsync(row.Email)
            ?? await users.CreateAsync(row.Email, string.IsNullOrWhiteSpace(row.DisplayName) ? row.Email : row.DisplayName, string.IsNullOrEmpty(row.Password) ? null : row.Password, []);
        if (members.IsMember(user.Id, organization))
            throw new PlatformException(T("{0} is already a member of organization '{1}'.", row.Email.Trim(), organization));
        await members.SaveAsync(organization, user.Id, row.Role, MemberSource.Local, cancellationToken);
        if (row.Role == OrganizationRole.Owner)
            await GrantAsync(user.Id, organization, cancellationToken);
        return await ReloadAsync(organization, user.Id, cancellationToken);
    }

    public override async Task<OrganizationMember> ModifyAsync(OrganizationMember row, CancellationToken cancellationToken)
    {
        here.RequireLocal();
        here.Scope.Require(row.CustomerCode);
        var current = members.Of(row.CustomerCode).FirstOrDefault(m => m.UserId == row.UserId) ?? throw new PlatformException(T("The member no longer exists."));
        if (current.Role == OrganizationRole.Owner && row.Role != OrganizationRole.Owner)
            RequireAnotherOwner(members, row.CustomerCode, row.UserId);
        await members.SaveAsync(current.CustomerCode, row.UserId, row.Role, MemberSource.Local, cancellationToken);
        if (row.Role == OrganizationRole.Owner && current.Role != OrganizationRole.Owner)
            await GrantAsync(row.UserId, current.CustomerCode, cancellationToken);
        return await ReloadAsync(current.CustomerCode, row.UserId, cancellationToken);
    }

    public override async Task DeleteAsync(OrganizationMember row, CancellationToken cancellationToken)
    {
        here.RequireLocal();
        here.Scope.Require(row.CustomerCode);
        RequireAnotherOwner(members, row.CustomerCode, row.UserId);
        await members.RemoveAsync(row.CustomerCode, row.UserId, cancellationToken);
        await assignments.ForgetMemberAsync(row.UserId, row.CustomerCode, cancellationToken);
    }

    /// <summary>Lanza si el usuario es el último propietario de la organización (DF0353).</summary>
    internal static void RequireAnotherOwner(OrganizationMembers members, string customerCode, Guid userId)
    {
        var owners = members.Of(customerCode).Where(m => m.Role == OrganizationRole.Owner).ToList();
        if (owners.Count == 1 && owners[0].UserId == userId)
            throw new PlatformException(T("Organization '{0}' would be left without an owner: make someone else owner first. ({1})", customerCode, AdminCenterErrors.LastOwner));
    }

    /// <summary>El SUPER por defecto del propietario en los entornos de la organización.</summary>
    private async Task GrantAsync(Guid userId, string organization, CancellationToken cancellationToken)
    {
        var environments = (await control.ListEnvironmentsAsync(cancellationToken)).Where(e => string.Equals(e.Environment.CustomerCode, organization, StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Environment.Name);
        await assignments.GrantOwnerDefaultsAsync(userId, organization, environments, cancellationToken);
    }

    private async Task<OrganizationMember> ReloadAsync(string organization, Guid userId, CancellationToken cancellationToken)
        => (await ReadAsync(TableSourceQuery.All, cancellationToken)).First(m => m.CustomerCode == organization && m.UserId == userId);
}

/// <summary>
/// Los usuarios de toda la plataforma en el centro de administración (26/11/2026), solo para su personal: un técnico no
/// cambia ni borra superadministradores ni técnicos (DF0352). Con el Hub, las personas se crean al iniciar sesión.
/// </summary>
public sealed class CenterUserSource(UserService users, OrganizationMembers members, ICurrentUser me, SecurityHere here) : TableSource<CenterUser>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override bool CanAccess(ICurrentUser user) => here.Scope.IsStaff;

    public override async Task<IReadOnlyList<CenterUser>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var external = await users.ExternalIdsAsync(cancellationToken);
        return [.. (await users.ListAsync(cancellationToken)).Select(u => new CenterUser
        {
            SystemId = u.Id, Email = u.Email, DisplayName = u.DisplayName, UserCode = u.UserCode, Locked = u.Locked, PlatformRoles = string.Join(", ", u.Roles),
            Organizations = string.Join(", ", members.OrganizationsOf(u.Id).Select(m => m.Role == OrganizationRole.Owner ? $"{m.CustomerCode} ({T("owner")})" : m.CustomerCode)),
            External = external.Contains(u.Id), SignsInExternally = here.ExternalSignIn,
        })];
    }

    public override async Task<CenterUser> InsertAsync(CenterUser row, CancellationToken cancellationToken)
    {
        here.Scope.RequireStaff();
        here.RequireLocal();
        here.RequireNoPassword(row.Password);
        var created = await users.CreateAsync(row.Email, row.DisplayName, string.IsNullOrEmpty(row.Password) ? null : row.Password, [], row.UserCode);
        return await ReloadAsync(created.Id, cancellationToken);
    }

    public override async Task<CenterUser> ModifyAsync(CenterUser row, CancellationToken cancellationToken)
    {
        var current = await RequireManageableAsync(row.SystemId, cancellationToken);
        if (row.DisplayName != current.DisplayName || (row.UserCode ?? "") != (current.UserCode ?? ""))
            await users.UpdateAsync(row.SystemId, row.DisplayName, PlatformUserSource.Split(current.PlatformRoles), row.UserCode ?? string.Empty);
        if (!string.IsNullOrEmpty(row.Password))
        {
            here.RequireNoPassword(row.Password);
            await users.ResetPasswordAsync(row.SystemId, row.Password);
        }
        if (row.Locked != current.Locked)
            await users.SetLockedAsync(row.SystemId, row.Locked);
        return await ReloadAsync(row.SystemId, cancellationToken);
    }

    public override async Task DeleteAsync(CenterUser row, CancellationToken cancellationToken)
    {
        await RequireManageableAsync(row.SystemId, cancellationToken);
        foreach (var membership in members.OrganizationsOf(row.SystemId).Where(m => m.Role == OrganizationRole.Owner))
            OrganizationMemberSource.RequireAnotherOwner(members, membership.CustomerCode, row.SystemId);
        await users.DeleteAsync(row.SystemId, me.UserId);
        await members.ForgetUserAsync(row.SystemId, cancellationToken);
    }

    /// <summary>Quita el enlace del usuario con su identidad externa (acción «Unlink sign-in», solo el personal de la plataforma).</summary>
    public async Task UnlinkAsync(Guid id, CancellationToken cancellationToken)
    {
        await RequireManageableAsync(id, cancellationToken);
        await users.UnlinkExternalAsync(id);
    }

    /// <summary>La fila del usuario, si quien actúa puede cambiarlo: un técnico no toca al personal de la plataforma.</summary>
    private async Task<CenterUser> RequireManageableAsync(Guid id, CancellationToken cancellationToken)
    {
        here.Scope.RequireStaff();
        var current = await ReloadAsync(id, cancellationToken);
        if (here.Scope.Level != AdminCenterLevel.Super && PlatformUserSource.Split(current.PlatformRoles).Any(r => SecurityDefaults.StaffRoles.Contains(r)))
            throw new PermissionDeniedException(T("Only a super administrator manages super administrators and technicians. ({0})", AdminCenterErrors.StaffOnlyBySuper));
        return current;
    }

    private async Task<CenterUser> ReloadAsync(Guid id, CancellationToken cancellationToken)
        => (await ReadAsync(TableSourceQuery.All, cancellationToken)).FirstOrDefault(u => u.SystemId == id) ?? throw new PlatformException(T("The user no longer exists."));
}

/// <summary>Los roles de la plataforma de cada usuario; Administrator y Technician solo los da y los quita el superadministrador.</summary>
public sealed class CenterUserRoleSource(UserService users, SecurityHere here) : TableSource<CenterUserRole>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Delete;

    public override bool CanAccess(ICurrentUser user) => here.Scope.IsStaff;

    public override async Task<IReadOnlyList<CenterUserRole>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var list = await users.ListAsync(cancellationToken);
        if (query.TryGet<Guid>(nameof(CenterUserRole.UserId), out var userId))
            list = [.. list.Where(u => u.Id == userId)];
        return [.. list.SelectMany(u => u.Roles.Select(role => new CenterUserRole { UserId = u.Id, RoleName = role }))];
    }

    public override async Task<CenterUserRole> InsertAsync(CenterUserRole row, CancellationToken cancellationToken)
    {
        var user = await FindAsync(row.UserId, cancellationToken);
        Require(user, row.RoleName);
        if (user.Roles.Contains(row.RoleName, StringComparer.Ordinal))
            throw new PlatformException(T("The user already has the role {0}.", row.RoleName));
        await users.UpdateAsync(user.Id, user.DisplayName, [.. user.Roles, row.RoleName], user.UserCode ?? string.Empty);
        return row;
    }

    public override async Task DeleteAsync(CenterUserRole row, CancellationToken cancellationToken)
    {
        var user = await FindAsync(row.UserId, cancellationToken);
        Require(user, row.RoleName);
        await users.UpdateAsync(user.Id, user.DisplayName, [.. user.Roles.Where(r => r != row.RoleName)], user.UserCode ?? string.Empty);
    }

    private void Require(UserSummary user, string role)
    {
        here.Scope.RequireStaff();
        if (here.Scope.Level != AdminCenterLevel.Super
            && (SecurityDefaults.StaffRoles.Contains(role) || user.Roles.Any(r => SecurityDefaults.StaffRoles.Contains(r))))
            throw new PermissionDeniedException(T("Only a super administrator manages super administrators and technicians. ({0})", AdminCenterErrors.StaffOnlyBySuper));
    }

    private async Task<UserSummary> FindAsync(Guid id, CancellationToken cancellationToken)
        => (await users.ListAsync(cancellationToken)).FirstOrDefault(u => u.Id == id) ?? throw new PlatformException(T("The user no longer exists."));
}

/// <summary>Los idiomas de la interfaz: los que trae traducidos la plataforma.</summary>
public sealed class PlatformLanguageSource : TableSource<PlatformLanguage>
{
    public override Task<IReadOnlyList<PlatformLanguage>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<PlatformLanguage>>([.. UserCultures.Languages.Select(l => new PlatformLanguage { Code = l, Name = UserCultures.LanguageName(l) })]);
}

/// <summary>Las regiones que se ofrecen, cada una con el nombre en su idioma.</summary>
public sealed class PlatformRegionSource : TableSource<PlatformRegion>
{
    public override Task<IReadOnlyList<PlatformRegion>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<PlatformRegion>>([.. UserCultures.Regions.Select(r => new PlatformRegion { Code = r, Name = UserCultures.RegionName(r) })]);
}

/// <summary>La configuración de quien la abre: una sola fila, la suya. Cualquiera con sesión.</summary>
public sealed class UserSettingsSource(UserService users, ICurrentUser me, DotFoundry.Runtime.UserTimeZone zone, AccountSecurity accounts,
    Microsoft.Extensions.Configuration.IConfiguration configuration) : TableSource<UserSettings>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Modify;

    public override async Task<IReadOnlyList<UserSettings>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var user = await users.FindAsync(me.UserId);
        // La clave solo se enseña mientras se configura: activada, ya no hace falta y no se vuelve a mostrar.
        var pending = user is { TwoFactorEnabled: false } ? await accounts.AuthenticatorAsync(user, UserSettingsCard.Issuer(configuration)) : null;
        return [new UserSettings
        {
            UserName = user?.Email ?? me.DisplayName, Language = UserCultures.Language(user?.Language), Region = UserCultures.Region(user?.Region),
            TimeZone = user?.TimeZone, Example = Example(user?.Language, user?.Region),
            TwoStepVerification = user?.TwoFactorEnabled == true,
            AuthenticatorKey = pending?.Key ?? string.Empty, AuthenticatorSetup = pending?.Uri ?? string.Empty,
        }];
    }

    public override async Task<UserSettings> ModifyAsync(UserSettings row, CancellationToken cancellationToken)
    {
        if (await users.FindAsync(me.UserId) is null)
            throw new PlatformException(T("Only a signed-in user has settings."));
        await users.SetCultureAsync(me.UserId, string.IsNullOrWhiteSpace(row.Language) ? null : row.Language, string.IsNullOrWhiteSpace(row.Region) ? null : row.Region);
        await users.SetTimeZoneAsync(me.UserId, row.TimeZone);
        // La zona vale ya en esta sesión; el idioma y la región, con «Apply» (recarga con la cookie de cultura).
        zone.Preferred = string.IsNullOrWhiteSpace(row.TimeZone) ? null : row.TimeZone.Trim();
        return (await ReadAsync(TableSourceQuery.All, cancellationToken))[0];
    }

    /// <summary>Una fecha y un importe con la región (o la del idioma, o la actual).</summary>
    internal static string Example(string? language, string? region)
    {
        var culture = UserCultures.Region(region) is { } r ? CultureInfo.GetCultureInfo(r)
            : UserCultures.Language(language) is { } l ? CultureInfo.GetCultureInfo(UserCultures.RegionFor(l))
            : CultureInfo.CurrentCulture;
        var now = DateTime.Now;
        return string.Join(" · ", now.ToString("D", culture), now.ToString("t", culture), 1234567.89m.ToString("N2", culture));
    }
}
