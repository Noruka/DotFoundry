using static DotFoundry.Globalization.Translations;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Security.Model;
using DotFoundry.Tables;

namespace DotFoundry.Security.Services;

/// <summary>Un usuario con sus roles, para la pantalla de usuarios.</summary>
public sealed record UserSummary(Guid Id, string Email, string DisplayName, IReadOnlyList<string> Roles, bool Locked, string? UserCode = null);

/// <summary>Alta, edición, contraseña, bloqueo y borrado de usuarios (página «Users», <c>PlatformUserList</c>).</summary>
public sealed partial class UserService(SecurityDbContext db, UserManager<AppUser> users)
{
    [GeneratedRegex("^[A-Z0-9][A-Z0-9._-]{0,49}$")]
    private static partial Regex CodePattern();

    /// <summary>Un código de usuario en su forma guardada (mayúsculas, sin espacios); null si viene vacío.</summary>
    public static string? NormalizeCode(string? code)
    {
        var normalized = code?.Trim().ToUpperInvariant();
        return string.IsNullOrEmpty(normalized) ? null : normalized;
    }

    /// <summary>Lanza si el código no tiene la forma de un código de usuario (letras, cifras, punto, guion, hasta 50).</summary>
    public static void CheckCode(string code)
    {
        if (!CodePattern().IsMatch(code))
            throw new PlatformException(T("'{0}' is not a valid user code: use up to 50 letters, digits, '.', '_' or '-'.", code));
    }

    /// <summary>Un código libre a partir del correo (<c>eva.ruiz@…</c> → <c>EVA.RUIZ</c>, y <c>EVA.RUIZ2</c> si ya existe).</summary>
    public async Task<string> SuggestCodeAsync(string email, Guid? except = null, CancellationToken cancellationToken = default)
    {
        var local = email.Split('@')[0].ToUpperInvariant();
        var stem = new string(local.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-').ToArray()).TrimStart('.', '_', '-');
        if (stem.Length == 0) stem = "USER";
        if (stem.Length > 45) stem = stem[..45];
        var taken = await db.Users.AsNoTracking().Where(u => u.UserCode != null && u.UserCode.StartsWith(stem) && u.Id != except)
            .Select(u => u.UserCode!).ToListAsync(cancellationToken);
        if (!taken.Contains(stem)) return stem;
        for (var i = 2; ; i++)
            if (!taken.Contains(stem + i)) return stem + i;
    }

    /// <summary>Da código a los usuarios que no lo tienen (los creados antes de existir el campo); lo llama el arranque.</summary>
    public async Task EnsureCodesAsync(CancellationToken cancellationToken = default)
    {
        foreach (var user in await db.Users.Where(u => u.UserCode == null).OrderBy(u => u.Email).ToListAsync(cancellationToken))
        {
            user.UserCode = await SuggestCodeAsync(user.Email ?? user.UserName ?? "user", user.Id, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task<string> CodeForAsync(string? requested, string email, Guid? except)
    {
        var code = NormalizeCode(requested);
        if (code is null) return await SuggestCodeAsync(email, except);
        CheckCode(code);
        if (await db.Users.AnyAsync(u => u.UserCode == code && u.Id != except))
            throw new PlatformException(T("The user code '{0}' is already used by another user.", code));
        return code;
    }

    public async Task<List<UserSummary>> ListAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var list = await db.Users.AsNoTracking()
            .OrderBy(u => u.Email)
            .Select(u => new
            {
                u.Id, u.Email, u.DisplayName, u.LockoutEnd, u.UserCode,
                Roles = db.UserRoles.Where(ur => ur.UserId == u.Id).Join(db.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => r.Name!).OrderBy(n => n).ToList(),
            })
            .ToListAsync(cancellationToken);
        return list.Select(u => new UserSummary(u.Id, u.Email ?? "", u.DisplayName, u.Roles, u.LockoutEnd > now, u.UserCode)).ToList();
    }

    public Task<AppUser?> FindAsync(Guid id) => users.FindByIdAsync(id.ToString());

    /// <summary>El usuario con ese correo, si existe.</summary>
    public Task<AppUser?> FindByEmailAsync(string email) => users.FindByEmailAsync(email.Trim());

    /// <summary>Los usuarios enlazados con un proveedor externo (el Hub o el modo Oidc): tienen <see cref="AppUser.ExternalSubject"/>.</summary>
    public async Task<HashSet<Guid>> ExternalIdsAsync(CancellationToken cancellationToken = default)
        => [.. await db.Users.AsNoTracking().Where(u => u.ExternalSubject != null).Select(u => u.Id).ToListAsync(cancellationToken)];

    /// <summary>Da de alta un usuario; sin código, se propone uno a partir del correo; sin contraseña, no puede entrar hasta que se le ponga.</summary>
    public async Task<AppUser> CreateAsync(string email, string displayName, string? password, IReadOnlyCollection<string> roles, string? userCode = null)
    {
        email = email.Trim();
        if (email.Length == 0) throw new PlatformException(T("The user needs an email."));
        var user = new AppUser { Id = Guid.CreateVersion7(), UserName = email, Email = email, EmailConfirmed = true, DisplayName = displayName.Trim(), LockoutEnabled = true,
            UserCode = await CodeForAsync(userCode, email, null) };
        // Sin contraseña (la ficha de usuario la pide después) el usuario existe pero no puede iniciar sesión.
        RoleService.Check(password is null ? await users.CreateAsync(user) : await users.CreateAsync(user, password));
        // La contraseña la puso otro: la persona la cambia al entrar por primera vez (03/12/2026, auditoría S-04).
        if (password is not null)
            await new AccountSecurity(users).RequirePasswordChangeAsync(user);
        if (roles.Count > 0)
            RoleService.Check(await users.AddToRolesAsync(user, roles));
        return user;
    }

    /// <summary>
    /// Cambia el nombre, el código y los roles. Al cambiar los roles o el código se renueva el sello de seguridad: su cookie
    /// se reevalúa en la siguiente validación. Cambiar el código no cambia las filas que guardaban el anterior.
    /// </summary>
    public async Task UpdateAsync(Guid id, string displayName, IReadOnlyCollection<string> roles, string? userCode = null)
    {
        var user = await users.FindByIdAsync(id.ToString()) ?? throw new PlatformException(T("The user no longer exists."));
        user.DisplayName = displayName.Trim();
        var code = userCode is null ? user.UserCode : await CodeForAsync(userCode, user.Email ?? "", user.Id);
        var codeChanged = code != user.UserCode;
        user.UserCode = code;
        RoleService.Check(await users.UpdateAsync(user));
        var current = await users.GetRolesAsync(user);
        var remove = current.Except(roles, StringComparer.Ordinal).ToList();
        var add = roles.Except(current, StringComparer.Ordinal).ToList();
        if (remove.Count > 0) RoleService.Check(await users.RemoveFromRolesAsync(user, remove));
        if (add.Count > 0) RoleService.Check(await users.AddToRolesAsync(user, add));
        if (remove.Count > 0 || add.Count > 0 || codeChanged) RoleService.Check(await users.UpdateSecurityStampAsync(user));
    }

    public async Task ResetPasswordAsync(Guid id, string password)
    {
        var user = await users.FindByIdAsync(id.ToString()) ?? throw new PlatformException(T("The user no longer exists."));
        var token = await users.GeneratePasswordResetTokenAsync(user);
        RoleService.Check(await users.ResetPasswordAsync(user, token, password));
        await new AccountSecurity(users).RequirePasswordChangeAsync(user);
    }

    /// <summary>Bloquea (sin fecha de fin) o desbloquea; un usuario bloqueado no puede iniciar sesión y su cookie deja de valer.</summary>
    /// <summary>
    /// Quita el enlace con la identidad externa (26/11/2026): la próxima vez que la persona entre por el proveedor se vuelve a
    /// enlazar por su correo, por ejemplo después de cambiar de proveedor. Cierra sus sesiones abiertas.
    /// </summary>
    public async Task UnlinkExternalAsync(Guid id)
    {
        var user = await users.FindByIdAsync(id.ToString()) ?? throw new PlatformException(T("The user no longer exists."));
        if (user.ExternalSubject is null) return;
        user.ExternalSubject = null;
        RoleService.Check(await users.UpdateAsync(user));
        RoleService.Check(await users.UpdateSecurityStampAsync(user));
    }

    public async Task SetLockedAsync(Guid id, bool locked)
    {
        var user = await users.FindByIdAsync(id.ToString()) ?? throw new PlatformException(T("The user no longer exists."));
        RoleService.Check(await users.SetLockoutEndDateAsync(user, locked ? DateTimeOffset.MaxValue : null));
        RoleService.Check(await users.UpdateSecurityStampAsync(user));
    }

    public async Task DeleteAsync(Guid id, Guid actingUserId)
    {
        if (id == actingUserId) throw new PlatformException(T("You cannot delete your own user."));
        var user = await users.FindByIdAsync(id.ToString());
        if (user is null) return;
        RoleService.Check(await users.DeleteAsync(user));
    }

    /// <summary>Cambio de contraseña del propio usuario (menú de usuario).</summary>
    public async Task ChangePasswordAsync(Guid id, string current, string password)
    {
        var user = await users.FindByIdAsync(id.ToString()) ?? throw new PlatformException(T("The user no longer exists."));
        RoleService.Check(await users.ChangePasswordAsync(user, current, password));
        await new AccountSecurity(users).PasswordChangedAsync(user);
    }

    /// <summary>
    /// Idioma y región del propio usuario («My settings», punto 17); null deja el del navegador. Se aplican con una recarga
    /// completa a <see cref="UserCultures.Path"/>, que escribe la cookie de cultura.
    /// </summary>
    public async Task SetCultureAsync(Guid id, string? language, string? region)
    {
        var user = await users.FindByIdAsync(id.ToString()) ?? throw new PlatformException(T("The user no longer exists."));
        if (language is not null && UserCultures.Language(language) is null)
            throw new PlatformException(T("The language {0} is not available.", language));
        if (region is not null && UserCultures.Region(region) is null)
            throw new PlatformException(T("The region {0} is not available.", region));
        user.Language = UserCultures.Language(language);
        user.Region = UserCultures.Region(region);
        RoleService.Check(await users.UpdateAsync(user));
    }

    /// <summary>
    /// Zona horaria del propio usuario («My settings», 13/11/2026; identificador IANA); null deja la del navegador. Se aplica
    /// al momento en la sesión (<see cref="DotFoundry.Runtime.UserTimeZone.Preferred"/>) y en las siguientes al abrirlas.
    /// </summary>
    public async Task SetTimeZoneAsync(Guid id, string? timeZone)
    {
        var user = await users.FindByIdAsync(id.ToString()) ?? throw new PlatformException(T("The user no longer exists."));
        timeZone = string.IsNullOrWhiteSpace(timeZone) ? null : timeZone.Trim();
        if (timeZone is not null && DotFoundry.Runtime.UserTimeZone.Find(timeZone) is null)
            throw new PlatformException(T("'{0}' is not a time zone. Use an IANA name such as Europe/Madrid.", timeZone));
        user.TimeZone = timeZone;
        RoleService.Check(await users.UpdateAsync(user));
    }
}
