using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Identity;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// Account and session protection codes (range <c>DF0390</c>–<c>DF0399</c>). The compiler does not produce them.
/// </summary>
public static class AuthenticationErrors
{
    /// <summary>Too many failed attempts from the same IP address: wait a few minutes.</summary>
    public const string TooManyAttempts = "DF0390";

    /// <summary>The two-step verification code (or the recovery code) is wrong.</summary>
    public const string InvalidTwoFactorCode = "DF0391";

    /// <summary>An administrator set the password and it must be changed before signing in.</summary>
    public const string MustChangePassword = "DF0392";

    /// <summary><c>DotFoundry:PublicUrl</c> is not an absolute http(s) address: the host does not start.</summary>
    public const string InvalidPublicUrl = "DF0393";

    /// <summary>
    /// An API client whose token is no longer valid: the client was deleted or its secret was regenerated.
    /// </summary>
    public const string ClientRevoked = "DF0394";
}

/// <summary>
/// Sign-in attempt limit per IP address: in addition to account lockout (ten failures, five minutes), an address that
/// fails <see cref="MaxFailures"/> times within <see cref="Window"/> cannot try again until the window passes, whatever
/// the account; this prevents trying passwords against many accounts. Kept in process memory (one instance; see
/// docs/deployment.md). Singleton.
/// </summary>
public sealed class LoginThrottle(TimeProvider time)
{
    public const int MaxFailures = 20;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _failures = new(StringComparer.Ordinal);

    /// <summary>Whether that address can try now.</summary>
    public bool IsAllowed(string? address)
    {
        if (_failures.TryGetValue(Key(address), out var failures))
            lock (failures)
            {
                Trim(failures);
                return failures.Count < MaxFailures;
            }
        return true;
    }

    /// <summary>Records a failed attempt (password, code or recovery code).</summary>
    public void Failed(string? address)
    {
        var failures = _failures.GetOrAdd(Key(address), _ => new Queue<DateTimeOffset>());
        lock (failures)
        {
            Trim(failures);
            failures.Enqueue(time.GetUtcNow());
        }
    }

    private void Trim(Queue<DateTimeOffset> failures)
    {
        var from = time.GetUtcNow() - Window;
        while (failures.Count > 0 && failures.Peek() < from)
            failures.Dequeue();
    }

    private static string Key(string? address) => string.IsNullOrWhiteSpace(address) ? "unknown" : address;
}

/// <summary>
/// Passwords set by someone else and two-step verification with an authenticator app (TOTP) on top of ASP.NET Core
/// Identity. No new tables: the "change password" flag is a user claim, and the key and recovery codes are Identity
/// tokens.
/// </summary>
public sealed class AccountSecurity(UserManager<AppUser> users)
{
    /// <summary>
    /// User claim: an administrator set the password (on creation or reset) and it must be changed at sign-in.
    /// </summary>
    public const string MustChangePasswordClaim = "dotfoundry:must_change_password";

    /// <summary>Recovery codes generated when two-step verification is turned on.</summary>
    public const int RecoveryCodes = 10;

    public async Task<bool> MustChangePasswordAsync(AppUser user)
        => (await users.GetClaimsAsync(user)).Any(c => c.Type == MustChangePasswordClaim);

    /// <summary>Marks the password as temporary (someone else set it).</summary>
    public async Task RequirePasswordChangeAsync(AppUser user)
    {
        if (!await MustChangePasswordAsync(user))
            RoleService.Check(await users.AddClaimAsync(user, new Claim(MustChangePasswordClaim, "1")));
    }

    /// <summary>The person set their own password: removes the flag.</summary>
    public async Task PasswordChangedAsync(AppUser user)
    {
        var claims = (await users.GetClaimsAsync(user)).Where(c => c.Type == MustChangePasswordClaim).ToList();
        if (claims.Count > 0)
            RoleService.Check(await users.RemoveClaimsAsync(user, claims));
    }

    /// <summary>
    /// Whether the person has to set up two-step verification before signing in: the instance requires it of platform
    /// staff (<see cref="SignInSettings.RequireStaffTwoFactor"/>) and they do not have it yet.
    /// </summary>
    public async Task<bool> MustSetUpTwoFactorAsync(AppUser user, SignInSettings settings)
        => settings.RequireStaffTwoFactor && !await users.GetTwoFactorEnabledAsync(user)
            && (await users.GetRolesAsync(user)).Any(r => SecurityDefaults.StaffRoles.Contains(r, StringComparer.OrdinalIgnoreCase));

    /// <summary>The authenticator app code or a recovery code (which is consumed).</summary>
    public async Task<bool> VerifyTwoFactorAsync(AppUser user, string? code)
    {
        var clean = (code ?? string.Empty).Replace(" ", string.Empty).Replace("-", string.Empty).Trim();
        if (clean.Length == 0)
            return false;
        if (clean.Length == 6 && clean.All(char.IsAsciiDigit)
            && await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, clean))
            return true;
        return (await users.RedeemTwoFactorRecoveryCodeAsync(user, (code ?? string.Empty).Trim())).Succeeded;
    }

    /// <summary>
    /// Starts setting up the app: a new key (the previous one stops working) and the <c>otpauth://</c> URL for the QR
    /// code.
    /// </summary>
    public async Task<(string Key, string Uri)> NewAuthenticatorAsync(AppUser user, string issuer)
    {
        RoleService.Check(await users.ResetAuthenticatorKeyAsync(user));
        return await AuthenticatorAsync(user, issuer) ?? throw new InvalidOperationException("The authenticator key was not saved.");
    }

    /// <summary>The key pending confirmation (set up but not turned on), or null.</summary>
    public async Task<(string Key, string Uri)?> AuthenticatorAsync(AppUser user, string issuer)
    {
        var key = await users.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(key))
            return null;
        var account = user.Email ?? user.UserName ?? user.Id.ToString();
        var uri = $"otpauth://totp/{UrlEncoder.Default.Encode(issuer)}:{UrlEncoder.Default.Encode(account)}?secret={key}&issuer={UrlEncoder.Default.Encode(issuer)}&digits=6";
        return (Format(key), uri);
    }

    /// <summary>
    /// Turns it on with the app's first code; returns the recovery codes, or null if the code is wrong.
    /// </summary>
    public async Task<IReadOnlyList<string>?> EnableTwoFactorAsync(AppUser user, string? code)
    {
        var clean = (code ?? string.Empty).Replace(" ", string.Empty).Replace("-", string.Empty);
        if (!await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, clean))
            return null;
        RoleService.Check(await users.SetTwoFactorEnabledAsync(user, true));
        return [.. await users.GenerateNewTwoFactorRecoveryCodesAsync(user, RecoveryCodes) ?? []];
    }

    /// <summary>New recovery codes; the previous ones stop working.</summary>
    public async Task<IReadOnlyList<string>> NewRecoveryCodesAsync(AppUser user)
        => [.. await users.GenerateNewTwoFactorRecoveryCodesAsync(user, RecoveryCodes) ?? []];

    /// <summary>Turns it off and forgets the key: turning it on again requires scanning a new one.</summary>
    public async Task DisableTwoFactorAsync(AppUser user)
    {
        RoleService.Check(await users.SetTwoFactorEnabledAsync(user, false));
        RoleService.Check(await users.RemoveAuthenticationTokenAsync(user, "[AspNetUserStore]", "AuthenticatorKey"));
        RoleService.Check(await users.UpdateSecurityStampAsync(user));
    }

    private static string Format(string key)
    {
        var text = new StringBuilder();
        for (var i = 0; i < key.Length; i += 4)
            text.Append(key.AsSpan(i, Math.Min(4, key.Length - i))).Append(' ');
        return text.ToString().TrimEnd().ToLowerInvariant();
    }
}
