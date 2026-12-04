using System.Security.Claims;
using DotFoundry.Extensions;

namespace DotFoundry.Runtime;

/// <summary>
/// Fixed user for tests and tools without authentication (for example xUnit tests). The web host registers
/// <c>PrincipalCurrentUser</c> (DotFoundry.Security) instead, which reads the identity from the cookie or the token.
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
