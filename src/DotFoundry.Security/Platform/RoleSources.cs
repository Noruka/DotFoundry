using Microsoft.EntityFrameworkCore;
using DotFoundry.Runtime.Environments;
using DotFoundry.Security.Services;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Security.Platform;

/// <summary>
/// The roles: shared ones and the organization's; shared items can only be changed by platform staff.
/// </summary>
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

/// <summary>
/// The sets of each role; adding or removing one saves the role. An organization's role only takes shared sets or its
/// own.
/// </summary>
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

    /// <summary>The set ids by code; a code that does not exist is a field error.</summary>
    public static async Task<IReadOnlyCollection<Guid>> IdsAsync(PermissionSetService sets, IEnumerable<string> codes, CancellationToken cancellationToken)
    {
        var all = (await sets.ListAsync(cancellationToken)).ToDictionary(s => s.Code, s => s.Id, StringComparer.Ordinal);
        return [.. codes.Select(code => all.TryGetValue(code, out var id) ? id
            : throw new FieldValidationException(nameof(PlatformRolePermissionSet.PermissionSetCode), T("'{0}' does not exist in {1}.", code, T("Permission sets"))))];
    }
}
