namespace DotFoundry.Security;

/// <summary>A platform user as seen from an environment: their code, name, email and language (<c>es-ES</c>; null means the browser's).</summary>
public sealed record PlatformUser(string Code, string Name, string? Email, string? Language = null);

/// <summary>
/// The platform users, for <see cref="Tables.UserCodeAttribute"/> fields: searching them (the card's dropdown) and
/// checking that a code exists. Users belong to the platform, not to the environment.
/// </summary>
public interface IUserDirectory
{
    /// <summary>Users whose code, name or email contains <paramref name="text"/> (all if empty), ordered by code.</summary>
    Task<IReadOnlyList<PlatformUser>> SearchAsync(string? text, int skip, int take, CancellationToken cancellationToken = default);

    /// <summary>The user with that code (case-insensitive), or null.</summary>
    Task<PlatformUser?> FindAsync(string code, CancellationToken cancellationToken = default);
}
