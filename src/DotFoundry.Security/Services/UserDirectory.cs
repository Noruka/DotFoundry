using Microsoft.EntityFrameworkCore;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>Los usuarios de la plataforma para los campos <c>[UserCode]</c> (<see cref="IUserDirectory"/>), leídos de Identity.</summary>
public sealed class UserDirectory(SecurityDbContext db) : IUserDirectory
{
    public async Task<IReadOnlyList<PlatformUser>> SearchAsync(string? text, int skip, int take, CancellationToken cancellationToken = default)
    {
        var query = db.Users.AsNoTracking().Where(u => u.UserCode != null);
        if (!string.IsNullOrWhiteSpace(text))
        {
            var pattern = $"%{text.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            query = query.Where(u => EF.Functions.ILike(u.UserCode!, pattern) || EF.Functions.ILike(u.DisplayName, pattern) || EF.Functions.ILike(u.Email!, pattern));
        }
        var rows = await query.OrderBy(u => u.UserCode).Skip(skip).Take(take)
            .Select(u => new { u.UserCode, u.DisplayName, u.Email }).ToListAsync(cancellationToken);
        return rows.Select(u => new PlatformUser(u.UserCode!, string.IsNullOrWhiteSpace(u.DisplayName) ? u.Email ?? u.UserCode! : u.DisplayName, u.Email)).ToList();
    }

    public async Task<PlatformUser?> FindAsync(string code, CancellationToken cancellationToken = default)
    {
        var normalized = UserService.NormalizeCode(code);
        if (normalized is null) return null;
        var user = await db.Users.AsNoTracking().Where(u => u.UserCode == normalized)
            .Select(u => new { u.UserCode, u.DisplayName, u.Email, u.Language }).FirstOrDefaultAsync(cancellationToken);
        return user is null ? null : new PlatformUser(user.UserCode!, string.IsNullOrWhiteSpace(user.DisplayName) ? user.Email ?? user.UserCode! : user.DisplayName, user.Email, user.Language);
    }
}
