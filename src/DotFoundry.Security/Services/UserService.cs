using static DotFoundry.Globalization.Translations;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Security.Model;
using DotFoundry.Tables;

namespace DotFoundry.Security.Services;

/// <summary>A user with their roles, for the users screen.</summary>
public sealed record UserSummary(Guid Id, string Email, string DisplayName, IReadOnlyList<string> Roles, bool Locked, string? UserCode = null);

/// <summary>
/// Creates, edits, sets passwords for, blocks and deletes users ("Users" page, <c>PlatformUserList</c>).
/// </summary>
public sealed partial class UserService(SecurityDbContext db, UserManager<AppUser> users)
{
    [GeneratedRegex("^[A-Z0-9][A-Z0-9._-]{0,49}$")]
    private static partial Regex CodePattern();

    /// <summary>A user code in its stored form (uppercase, no spaces); null if empty.</summary>
    public static string? NormalizeCode(string? code)
    {
        var normalized = code?.Trim().ToUpperInvariant();
        return string.IsNullOrEmpty(normalized) ? null : normalized;
    }

    /// <summary>
    /// Throws if the code does not have the shape of a user code (letters, digits, dot, hyphen, up to 50).
    /// </summary>
    public static void CheckCode(string code)
    {
        if (!CodePattern().IsMatch(code))
            throw new PlatformException(T("'{0}' is not a valid user code: use up to 50 letters, digits, '.', '_' or '-'.", code));
    }

    /// <summary>
    /// A free code based on the email (<c>eva.ruiz@…</c> → <c>EVA.RUIZ</c>, and <c>EVA.RUIZ2</c> if taken).
    /// </summary>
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

    /// <summary>Gives a code to users without one (created before the field existed); called at startup.</summary>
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

    /// <summary>The user with that email, if any.</summary>
    public Task<AppUser?> FindByEmailAsync(string email) => users.FindByEmailAsync(email.Trim());

    /// <summary>
    /// The users linked to an external provider (the Hub or Oidc mode): they have
    /// <see cref="AppUser.ExternalSubject"/>.
    /// </summary>
    public async Task<HashSet<Guid>> ExternalIdsAsync(CancellationToken cancellationToken = default)
        => [.. await db.Users.AsNoTracking().Where(u => u.ExternalSubject != null).Select(u => u.Id).ToListAsync(cancellationToken)];

    /// <summary>
    /// Creates a user; without a code, one is proposed from the email; without a password, they cannot sign in until
    /// one is set.
    /// </summary>
    public async Task<AppUser> CreateAsync(string email, string displayName, string? password, IReadOnlyCollection<string> roles, string? userCode = null)
    {
        email = email.Trim();
        if (email.Length == 0) throw new PlatformException(T("The user needs an email."));
        var user = new AppUser { Id = Guid.CreateVersion7(), UserName = email, Email = email, EmailConfirmed = true, DisplayName = displayName.Trim(), LockoutEnabled = true,
            UserCode = await CodeForAsync(userCode, email, null) };
        // Without a password (the user card asks for it later) the user exists but cannot sign in.
        RoleService.Check(password is null ? await users.CreateAsync(user) : await users.CreateAsync(user, password));
        // Someone else set the password: the person changes it on first sign-in.
        if (password is not null)
            await new AccountSecurity(users).RequirePasswordChangeAsync(user);
        if (roles.Count > 0)
            RoleService.Check(await users.AddToRolesAsync(user, roles));
        return user;
    }

    /// <summary>
    /// Changes the name, code and roles. Changing roles or the code renews the security stamp, so the user's cookie is
    /// re-evaluated at the next validation. Changing the code does not change rows that stored the previous one.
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

    /// <summary>
    /// Removes the link to the external identity: the next time the person signs in through the provider they are linked
    /// again by email, for example after switching providers. Ends their open sessions.
    /// </summary>
    public async Task UnlinkExternalAsync(Guid id)
    {
        var user = await users.FindByIdAsync(id.ToString()) ?? throw new PlatformException(T("The user no longer exists."));
        if (user.ExternalSubject is null) return;
        user.ExternalSubject = null;
        RoleService.Check(await users.UpdateAsync(user));
        RoleService.Check(await users.UpdateSecurityStampAsync(user));
    }

    /// <summary>
    /// Blocks (with no end date) or unblocks; a blocked user cannot sign in and their cookie stops being valid.
    /// </summary>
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

    /// <summary>The user's own password change (user menu).</summary>
    public async Task ChangePasswordAsync(Guid id, string current, string password)
    {
        var user = await users.FindByIdAsync(id.ToString()) ?? throw new PlatformException(T("The user no longer exists."));
        RoleService.Check(await users.ChangePasswordAsync(user, current, password));
        await new AccountSecurity(users).PasswordChangedAsync(user);
    }

    /// <summary>
    /// The user's own language and region ("My settings"); null leaves the browser's. They are applied with a full reload
    /// to <see cref="UserCultures.Path"/>, which writes the culture cookie.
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
    /// The user's own time zone ("My settings"; IANA identifier); null leaves the browser's. It applies immediately to the
    /// session (<see cref="DotFoundry.Runtime.UserTimeZone.Preferred"/>) and to later sessions when they open.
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
