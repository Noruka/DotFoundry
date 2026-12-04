using System.Security.Claims;
using DotFoundry.Extensions;

namespace DotFoundry.Runtime;

/// <summary>
/// Usuario fijo para pruebas y herramientas sin autenticación (por ejemplo las pruebas de xunit). El host web registra
/// en su lugar <c>PrincipalCurrentUser</c> (DotFoundry.Security), que lee la identidad de la cookie o del token.
/// </summary>
public sealed class DevelopmentUser : ICurrentUser
{
    public static readonly Guid Id = new("00000000-0000-0000-0000-00000000dead");
    public Guid UserId => Id;
    public string DisplayName => "Developer";
    public ClaimsPrincipal Principal { get; } = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Id.ToString()), new Claim(ClaimTypes.Name, "Developer")], "Development"));
    public IReadOnlyCollection<string> Roles => [];
    public string? UserCode => "DEV";
}
