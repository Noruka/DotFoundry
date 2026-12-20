using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using DotFoundry.Runtime.Email;
using DotFoundry.Security.Model;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Security.Services;

/// <summary>Account recovery and sign-in codes (range <c>DF0550</c>–<c>DF0559</c>, shared with the instance email).</summary>
public static class AccountRecoveryErrors
{
    /// <summary>A password reset or welcome link that was used, expired, belongs to someone else or was altered.</summary>
    public const string LinkInvalid = "DF0552";

    /// <summary>Too many password reset requests for an address or from an IP address: nothing is sent (server log only).</summary>
    public const string Throttled = "DF0553";
}

/// <summary>The system emails of account recovery: their codes and built-in texts.</summary>
public static class AccountEmails
{
    public const string PasswordReset = "PasswordReset";
    public const string PasswordChanged = "PasswordChanged";
    public const string Welcome = "Welcome";

    /// <summary>The templates, registered with the instance email (<see cref="SystemEmailService"/>).</summary>
    public static IEnumerable<SystemEmailTemplateDefinition> Templates()
    {
        var texts = typeof(AccountEmails).Assembly;
        yield return new(PasswordReset, "Password reset",
            "Reset your {{InstanceName}} password",
            "Hello {{UserName}},\n\nSomeone asked to reset the password of your {{InstanceName}} account. Choose a new one with this link:\n\n[Choose a new password]({{Link}})\n\nThe link works once and expires in {{ExpiresInMinutes}} minutes. If you did not ask for it, ignore this email: your password does not change.",
            ["Link", "ExpiresInMinutes"], texts);
        yield return new(PasswordChanged, "Password changed",
            "Your {{InstanceName}} password was changed",
            "Hello {{UserName}},\n\nThe password of your {{InstanceName}} account was changed on {{ChangedAt}}, and every open session was closed.\n\nIf it was not you, contact an administrator straight away.",
            ["ChangedAt"], texts);
        yield return new(Welcome, "Welcome",
            "Your {{InstanceName}} account",
            "Hello {{UserName}},\n\n{{InvitedBy}} created an account for you in {{InstanceName}} with this email address. Choose your password to start:\n\n[Choose your password]({{Link}})\n\nThe link works once and expires in {{ExpiresInHours}} hours. When it expires, use \"Forgot your password?\" on the sign-in screen.",
            ["Link", "ExpiresInHours", "InvitedBy"], texts);
    }
}

/// <summary>The welcome link's token provider: like the password reset one, with a longer life.</summary>
public sealed class WelcomeTokenProvider(IDataProtectionProvider protection, IOptions<WelcomeTokenProviderOptions> options, ILogger<DataProtectorTokenProvider<AppUser>> logger)
    : DataProtectorTokenProvider<AppUser>(protection, options, logger)
{
    public const string ProviderName = "DotFoundryWelcome";
}

public sealed class WelcomeTokenProviderOptions : DataProtectionTokenProviderOptions
{
    public WelcomeTokenProviderOptions()
    {
        Name = WelcomeTokenProvider.ProviderName;
        // The upper bound: the lifetime set in Sign-in Settings is checked on top (AccountRecovery).
        TokenLifespan = TimeSpan.FromHours(SignInSettingsService.MaxWelcomeHours);
    }
}

/// <summary>
/// Limits password reset requests: at most <see cref="PerAddress"/> per email address and <see cref="PerIp"/> per IP
/// address within <see cref="Window"/>. In process memory, like <see cref="LoginThrottle"/>. Singleton.
/// </summary>
public sealed class RecoveryThrottle(TimeProvider time)
{
    public const int PerAddress = 5;
    public const int PerIp = 20;
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _requests = new(StringComparer.Ordinal);

    /// <summary>Counts a request and says whether it may go ahead.</summary>
    public bool TryRequest(string email, string? ip)
        => Take("email:" + email.Trim().ToUpperInvariant(), PerAddress) & Take("ip:" + (string.IsNullOrWhiteSpace(ip) ? "unknown" : ip), PerIp);

    private bool Take(string key, int max)
    {
        var requests = _requests.GetOrAdd(key, _ => new Queue<DateTimeOffset>());
        lock (requests)
        {
            var from = time.GetUtcNow() - Window;
            while (requests.Count > 0 && requests.Peek() < from)
                requests.Dequeue();
            if (requests.Count >= max)
                return false;
            requests.Enqueue(time.GetUtcNow());
            return true;
        }
    }
}

/// <summary>
/// Password reset and welcome links for local users, sent through the instance email. A link carries the user and a
/// single-use token: Identity's tokens depend on the security stamp, which changes when the password is set, so a link
/// works once. Not available with external sign-in. Scoped.
/// </summary>
public sealed class AccountRecovery(UserManager<AppUser> users, AccountSecurity accounts, SystemEmailService emails, PlatformIdentityOptions identity,
    RecoveryThrottle throttle, TimeProvider time, ILogger<AccountRecovery> logger, SignInSettingsService? settings = null,
    Microsoft.AspNetCore.DataProtection.IDataProtectionProvider? protection = null)
{
    public const string ResetPath = "/account/reset-password";
    public const string ForgotPath = "/account/forgot-password";
    public const string ResetPurpose = "reset";
    public const string WelcomePurpose = "welcome";

    /// <summary>The upper bound of a reset link; Sign-in Settings sets a shorter one (30 minutes by default).</summary>
    public static readonly TimeSpan MaxResetLifetime = TimeSpan.FromMinutes(SignInSettingsService.MaxResetMinutes);

    /// <summary>Whether people can be sent links: local sign-in, a known public address and an instance email account.</summary>
    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
        => !identity.ExternalSignIn && emails.BaseAddress is not null && await emails.IsConfiguredAsync(cancellationToken);

    /// <summary>
    /// Whether "Forgot your password?" is offered: links can be sent and Sign-in Settings allows it. An administrator
    /// can still send a reset link from a user card when it does not.
    /// </summary>
    public async Task<bool> CanResetAsync(CancellationToken cancellationToken = default)
        => (await SettingsAsync(cancellationToken)).AllowPasswordReset && await IsAvailableAsync(cancellationToken);

    /// <summary>How long a reset link works, as Sign-in Settings says.</summary>
    public async Task<TimeSpan> ResetLifetimeAsync(CancellationToken cancellationToken = default)
        => TimeSpan.FromMinutes((await SettingsAsync(cancellationToken)).ResetLinkMinutes);

    /// <summary>How long a welcome link works, as Sign-in Settings says.</summary>
    public async Task<TimeSpan> WelcomeLifetimeAsync(CancellationToken cancellationToken = default)
        => TimeSpan.FromHours((await SettingsAsync(cancellationToken)).WelcomeLinkHours);

    private async Task<SignInSettings> SettingsAsync(CancellationToken cancellationToken)
        => settings is null ? new SignInSettings() : await settings.GetAsync(cancellationToken);

    /// <summary>
    /// "Forgot your password?": sends a reset link if the address belongs to a user who can sign in. It says nothing
    /// either way, so the screen cannot be used to find out who has an account.
    /// </summary>
    public async Task RequestAsync(string? email, string? ip, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(email) || !await CanResetAsync(cancellationToken))
            return;
        if (!throttle.TryRequest(email, ip))
        {
            logger.LogWarning("Password reset request for {Email} from {Address} ignored: too many requests. ({Code})", email, ip, AccountRecoveryErrors.Throttled);
            return;
        }
        var user = await users.FindByEmailAsync(email.Trim());
        if (user is null || IsBlocked(user))
            return;
        try
        {
            await SendResetAsync(user, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The password reset link for user {User} could not be queued.", user.Id);
        }
    }

    /// <summary>An administrator sends the reset link ("Send password reset link"); throws if it cannot be sent.</summary>
    public async Task SendResetLinkAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await RequireAvailableAsync(cancellationToken);
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw new PlatformException(T("The user no longer exists."));
        if (IsBlocked(user))
            throw new PlatformException(T("The user is locked: unlock them before sending a link."));
        await SendResetAsync(user, cancellationToken);
    }

    /// <summary>
    /// A new local user without a password gets a link to choose it. Returns false, without throwing, if nothing was
    /// queued: no instance email account, external sign-in or a failure (logged).
    /// </summary>
    public async Task<bool> SendWelcomeAsync(AppUser user, string? invitedBy, CancellationToken cancellationToken = default)
    {
        if (!await IsAvailableAsync(cancellationToken) || string.IsNullOrEmpty(user.Email))
            return false;
        try
        {
            var token = await users.GenerateUserTokenAsync(user, WelcomeTokenProvider.ProviderName, WelcomePurpose);
            await emails.SendAsync(AccountEmails.Welcome, Recipient(user), new Dictionary<string, string?>
            {
                ["Link"] = Link(user, WelcomePurpose, token),
                ["ExpiresInHours"] = ((int)(await WelcomeLifetimeAsync(cancellationToken)).TotalHours).ToString(CultureInfo.InvariantCulture),
                ["InvitedBy"] = string.IsNullOrWhiteSpace(invitedBy) ? emails.InstanceName : invitedBy,
            }, cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The user exists either way: an administrator can still send a reset link or set a password.
            logger.LogError(ex, "The welcome email for user {User} could not be queued.", user.Id);
            return false;
        }
    }

    /// <summary>The user a link belongs to, if the link is still valid; null otherwise.</summary>
    public async Task<AppUser?> ValidateAsync(string? userId, string? purpose, string? token)
    {
        if (identity.ExternalSignIn || string.IsNullOrEmpty(token) || await users.FindByIdAsync(userId ?? string.Empty) is not { } user || IsBlocked(user))
            return null;
        return await VerifyAsync(user, purpose, token) ? user : null;
    }

    /// <summary>
    /// Sets the new password with a valid link. The security stamp changes (the link stops working and open sessions
    /// end), a temporary lockout is lifted and the person gets a "password changed" email.
    /// </summary>
    public async Task<IdentityResult> CompleteAsync(AppUser user, string? purpose, string? token, string password, CancellationToken cancellationToken = default)
    {
        if (identity.ExternalSignIn || IsBlocked(user) || !await VerifyAsync(user, purpose, token))
            return IdentityResult.Failed(new IdentityError { Code = AccountRecoveryErrors.LinkInvalid, Description = InvalidLinkText });
        var reset = await users.GeneratePasswordResetTokenAsync(user);
        var result = await users.ResetPasswordAsync(user, reset, password);
        if (!result.Succeeded)
            return result;
        await accounts.PasswordChangedAsync(user);
        await users.ResetAccessFailedCountAsync(user);
        if (await users.GetLockoutEndDateAsync(user) is { } end && end > time.GetUtcNow())
            RoleService.Check(await users.SetLockoutEndDateAsync(user, null));
        if (!user.EmailConfirmed)
        {
            user.EmailConfirmed = true;
            RoleService.Check(await users.UpdateAsync(user));
        }
        try
        {
            await emails.SendAsync(AccountEmails.PasswordChanged, Recipient(user), new Dictionary<string, string?>
            {
                ["ChangedAt"] = SystemEmailService.WithCulture(user.Language ?? "en", () => time.GetUtcNow().ToString("f", CultureInfo.CurrentUICulture) + " UTC"),
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "The password changed notice for user {User} could not be queued.", user.Id);
        }
        return result;
    }

    /// <summary>What the reset screen says about a link that does not work.</summary>
    public static string InvalidLinkText => T("This link no longer works: it was already used, it expired or it is not complete. Ask for a new one. ({0})", AccountRecoveryErrors.LinkInvalid);

    private async Task SendResetAsync(AppUser user, CancellationToken cancellationToken)
    {
        var token = await users.GeneratePasswordResetTokenAsync(user);
        await emails.SendAsync(AccountEmails.PasswordReset, Recipient(user), new Dictionary<string, string?>
        {
            ["Link"] = Link(user, ResetPurpose, token),
            ["ExpiresInMinutes"] = ((int)(await ResetLifetimeAsync(cancellationToken)).TotalMinutes).ToString(CultureInfo.InvariantCulture),
        }, cancellationToken);
    }

    private async Task<bool> VerifyAsync(AppUser user, string? purpose, string? token) => purpose switch
    {
        ResetPurpose => await users.VerifyUserTokenAsync(user, users.Options.Tokens.PasswordResetTokenProvider, UserManager<AppUser>.ResetPasswordTokenPurpose, token ?? string.Empty)
            && IsFresh(token!, DefaultTokenProtector, await ResetLifetimeAsync(CancellationToken.None)),
        WelcomePurpose => await users.VerifyUserTokenAsync(user, WelcomeTokenProvider.ProviderName, WelcomePurpose, token ?? string.Empty)
            && IsFresh(token!, WelcomeTokenProvider.ProviderName, await WelcomeLifetimeAsync(CancellationToken.None)),
        _ => false,
    };

    /// <summary>The protector name of Identity's default token provider, which issues the reset tokens.</summary>
    private const string DefaultTokenProtector = "DataProtectorTokenProvider";

    /// <summary>
    /// The token providers only know their upper bound; the lifetime set in Sign-in Settings is checked here, from the
    /// creation time the token carries (its first field, in UTC ticks).
    /// </summary>
    private bool IsFresh(string token, string protectorName, TimeSpan lifetime)
    {
        if (protection is null) return true;
        try
        {
            var data = protection.CreateProtector(protectorName).Unprotect(Convert.FromBase64String(token));
            using var reader = new BinaryReader(new MemoryStream(data));
            var created = new DateTimeOffset(reader.ReadInt64(), TimeSpan.Zero);
            return created + lifetime >= time.GetUtcNow();
        }
        catch (Exception ex) when (ex is FormatException or System.Security.Cryptography.CryptographicException or EndOfStreamException or ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private async Task RequireAvailableAsync(CancellationToken cancellationToken)
    {
        if (identity.ExternalSignIn)
            throw new PlatformException(T("People sign in with {0}: their password is managed there.", identity.ProviderName));
        if (!await emails.IsConfiguredAsync(cancellationToken))
            throw new EmailException(SystemEmailErrors.NotConfigured, T("The instance has no email account: platform staff set it up in the Admin center, Instance Email."));
        if (emails.BaseAddress is null)
            throw new PlatformException(NoAddressText);
    }

    private static string NoAddressText => T("The instance does not know its own address: set DotFoundry:PublicUrl.");

    /// <summary>Locked by an administrator (no end date): no link is sent or accepted.</summary>
    private static bool IsBlocked(AppUser user) => user.LockoutEnd == DateTimeOffset.MaxValue;

    private static SystemEmailRecipient Recipient(AppUser user) => new(user.Email!, user.DisplayName, user.Language);

    private string Link(AppUser user, string purpose, string token)
    {
        var root = emails.BaseAddress?.AbsoluteUri ?? throw new PlatformException(NoAddressText);
        return $"{root.TrimEnd('/')}{ResetPath}?user={user.Id}&purpose={purpose}&token={Uri.EscapeDataString(token)}";
    }
}
