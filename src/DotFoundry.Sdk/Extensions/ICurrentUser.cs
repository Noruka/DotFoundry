using System.Security.Claims;

namespace DotFoundry.Extensions;

/// <summary>
/// Quién actúa: una persona con sesión (cookie), un cliente máquina a máquina (token de OpenIddict) o un proceso del
/// sistema (un job de Hangfire, el arranque). Los campos de sistema de las tablas se rellenan con <see cref="UserId"/>.
/// </summary>
public interface ICurrentUser
{
    /// <summary>Id del usuario o del cliente M2M, o <see cref="Guid.Empty"/> si actúa un proceso.</summary>
    Guid UserId { get; }
    string DisplayName { get; }

    /// <summary>La identidad con sus claims (roles incluidos). Un proceso tiene una identidad anónima.</summary>
    ClaimsPrincipal Principal { get; }

    /// <summary>Nombres de los roles de quien actúa (claims de rol).</summary>
    IReadOnlyCollection<string> Roles { get; }

    /// <summary>
    /// El código corto de la persona (<c>ADMIN</c>, <c>EVA</c>), el que guardan
    /// los campos <see cref="Tables.UserCodeAttribute"/> y al que se refiere el filtro <c>%me</c>. Null para un cliente
    /// M2M o un proceso del sistema.
    /// </summary>
    string? UserCode { get; }
}

/// <summary>
/// Entorno actual: cada entorno (Production o Sandbox) de un cliente es su
/// propia base de datos y tiene sus propias extensiones instaladas y sus empresas. Lo fija la sesión del usuario o el job.
/// </summary>
public interface ITenantContext
{
    /// <summary>Nombre del entorno actual (<c>production</c>, <c>sandbox-pruebas</c>...).</summary>
    string TenantId { get; }
}

/// <summary>
/// Empresa actual dentro del entorno. Las tablas por empresa se filtran por ella
/// y las filas nuevas se le asignan. <c>null</c> cuando actúa un proceso sin empresa (un job de plataforma, el centro de
/// administración): entonces no se filtra nada.
/// </summary>
public interface ICompanyContext
{
    string? CompanyName { get; }
}
