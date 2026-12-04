using DotFoundry.Extensions;

namespace DotFoundry.Runtime.Environments;

/// <summary>Cuánto administra alguien en el centro de administración (26/11/2026).</summary>
public enum AdminCenterLevel
{
    /// <summary>No entra en el centro.</summary>
    None,

    /// <summary>Propietario de una o varias organizaciones: solo lo suyo.</summary>
    Owner,

    /// <summary>Técnico de la plataforma: todo, salvo gestionar superadministradores y técnicos.</summary>
    Technician,

    /// <summary>Superadministrador: todo.</summary>
    Super,
}

/// <summary>
/// Lo que alguien administra en el centro de administración (26/11/2026): su nivel y, si es propietario, los códigos de
/// sus organizaciones (los clientes del plano de control). Los orígenes de las páginas del centro filtran filas y
/// acciones con él.
/// </summary>
public sealed record AdminCenterScope(AdminCenterLevel Level, IReadOnlySet<string> Organizations)
{
    public static AdminCenterScope None { get; } = new(AdminCenterLevel.None, new HashSet<string>());

    public static AdminCenterScope Super { get; } = new(AdminCenterLevel.Super, new HashSet<string>());

    /// <summary>Si entra en el centro.</summary>
    public bool IsAllowed => Level != AdminCenterLevel.None;

    /// <summary>Personal de la plataforma (superadministrador o técnico): ve y administra todas las organizaciones.</summary>
    public bool IsStaff => Level is AdminCenterLevel.Super or AdminCenterLevel.Technician;

    /// <summary>Si administra la organización (todas, el personal de la plataforma).</summary>
    public bool Covers(string? customerCode)
        => IsStaff || customerCode is not null && Organizations.Contains(customerCode);

    /// <summary>Un propietario de estas organizaciones.</summary>
    public static AdminCenterScope Owner(IEnumerable<string> organizations)
    {
        var set = new HashSet<string>(organizations, StringComparer.OrdinalIgnoreCase);
        return set.Count == 0 ? None : new AdminCenterScope(AdminCenterLevel.Owner, set);
    }
}

/// <summary>
/// Quién entra en el centro de administración (<c>/admin</c>) y qué administra allí (26/11/2026). Es el punto de enganche de
/// la seguridad: sin ella (pruebas) <see cref="AllowAllAdminCenterAccess"/> da el nivel de superadministrador; con ella, el
/// rol Administrator es superadministrador, Technician es técnico y los propietarios de organización lo son de las suyas.
/// </summary>
public interface IAdminCenterAccess
{
    /// <summary>Lo que administra quien actúa. Las implementaciones responden sin esperar.</summary>
    ValueTask<AdminCenterScope> ScopeAsync(ICurrentUser user, CancellationToken cancellationToken = default);
}

/// <summary>Sin autenticación registrada, el centro de administración está abierto, como el resto de la plataforma.</summary>
public sealed class AllowAllAdminCenterAccess : IAdminCenterAccess
{
    public ValueTask<AdminCenterScope> ScopeAsync(ICurrentUser user, CancellationToken cancellationToken = default) => ValueTask.FromResult(AdminCenterScope.Super);
}
