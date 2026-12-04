using DotFoundry.Metadata;

namespace DotFoundry.Security.Services;

/// <summary>
/// Traduce el permiso que declara una acción de página (<c>[PageAction(Permission = "…")]</c>) a los permisos RBAC.
/// Es el enganche para el autorizador de acciones del runtime (<c>IPageActionAuthorizer</c>): se registra un adaptador
/// que llama a <see cref="IsAllowed"/> con el <see cref="IPermissions"/> del usuario que actúa (ver docs/seguridad.md).
/// Sintaxis del permiso, varios separados por coma (hacen falta todos):
/// <list type="bullet">
/// <item><c>Read</c>, <c>Insert</c>, <c>Modify</c>, <c>Delete</c>: ese permiso sobre la tabla de la página.</item>
/// <item><c>esquema.tabla:Modify</c> (o <c>Read|Delete</c>): permisos sobre otra tabla, por su nombre físico.</item>
/// <item><c>page:Nombre.Completo.DelTipo</c>: ejecutar otra página.</item>
/// </list>
/// Sin permiso declarado, el autorizador pasa el del área (<see cref="PageActionMetadata.EffectivePermission"/>); aquí
/// <c>null</c> solo exige poder abrir la página.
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

    /// <summary>Las reglas por nombre solo las resuelve la implementación real; con permisos totales (pruebas) se conceden.</summary>
    private static bool ByName(IPermissions permissions, Func<PrincipalPermissions, bool> rule)
        => permissions is PrincipalPermissions principal ? rule(principal) : permissions.IsSuper;

    /// <summary><c>Read|Modify</c> o <c>Read,Modify</c> a banderas; un nombre desconocido es un error de la extensión.</summary>
    public static TablePermission Parse(string text)
    {
        var result = TablePermission.None;
        foreach (var part in text.Split(['|', '+'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            result |= Enum.Parse<TablePermission>(part, ignoreCase: true);
        return result;
    }
}
