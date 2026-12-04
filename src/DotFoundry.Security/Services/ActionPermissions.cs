using DotFoundry.Metadata;

namespace DotFoundry.Security.Services;

/// <summary>
/// Translates the permission a page action declares (<c>[PageAction(Permission = "…")]</c>) into RBAC permissions.
/// It is the hook for the runtime's action authorizer (<c>IPageActionAuthorizer</c>): an adapter is registered that
/// calls <see cref="IsAllowed"/> with the acting user's <see cref="IPermissions"/> (see docs/seguridad.md).
/// Permission syntax, several separated by commas (all are required):
/// <list type="bullet">
/// <item><c>Read</c>, <c>Insert</c>, <c>Modify</c>, <c>Delete</c>: that permission on the page's table.</item>
/// <item><c>schema.table:Modify</c> (or <c>Read|Delete</c>): permissions on another table, by its physical name.</item>
/// <item><c>page:Full.Type.Name</c>: run another page.</item>
/// </list>
/// Without a declared permission, the authorizer passes the area's (<see cref="PageActionMetadata.EffectivePermission"/>);
/// here <c>null</c> only requires being able to open the page.
/// </summary>
public static class ActionPermissions
{
    public static bool IsAllowed(IPermissions permissions, PageMetadata page, string? permission)
    {
        if (!permissions.CanRun(page.ClrType))
            return false;
        if (string.IsNullOrWhiteSpace(permission))
            return true;
        foreach (var rule in permission.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (rule.StartsWith("page:", StringComparison.OrdinalIgnoreCase))
            {
                if (!ByName(permissions, p => p.CanRunPage(rule[5..])))
                    return false;
                continue;
            }
            var colon = rule.IndexOf(':');
            var flags = Parse(colon < 0 ? rule : rule[(colon + 1)..]);
            if (colon < 0 ? !permissions.Can(page.Table.ClrType, flags) : !ByName(permissions, p => p.CanTable(rule[..colon], flags)))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Rules by name are only resolved by the real implementation; with full permissions (tests) they are granted.
    /// </summary>
    private static bool ByName(IPermissions permissions, Func<PrincipalPermissions, bool> rule)
        => permissions is PrincipalPermissions principal ? rule(principal) : permissions.IsSuper;

    /// <summary>
    /// <c>Read|Modify</c> or <c>Read,Modify</c> to flags; an unknown name is an error in the extension.
    /// </summary>
    public static TablePermission Parse(string text)
    {
        var result = TablePermission.None;
        foreach (var part in text.Split(['|', '+'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            result |= Enum.Parse<TablePermission>(part, ignoreCase: true);
        return result;
    }
}
