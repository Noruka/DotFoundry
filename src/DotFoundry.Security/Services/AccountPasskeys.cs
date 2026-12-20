using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using DotFoundry.Runtime.Email;
using DotFoundry.Security.Model;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Security.Services;

/// <summary>Passkey errors (<c>DF0554</c>–<c>DF0555</c>).</summary>
public static class PasskeyErrors
{
    /// <summary>The browser's passkey could not be verified, is not registered, or its account cannot sign in.</summary>
    public const string Rejected = "DF0554";

    /// <summary>The account already has the most passkeys it can have, the name is too long, or passkeys are turned off.</summary>
    public const string Limit = "DF0555";
}

/// <summary>A passkey of a user, as the screens show it.</summary>
public sealed record PasskeyEntry(string Id, string Name, DateTimeOffset CreatedAt, bool BackedUp);

/// <summary>
/// What the browser has to do: the options JSON for <c>navigator.credentials</c> and the state the server checks the
/// answer against. The state stays on the server (in the screen's memory) and is used once.
/// </summary>
public sealed record PasskeyCeremony(string OptionsJson, string State, Uri Origin);

/// <summary>
/// Passkeys (WebAuthn) for local sign-in, on top of ASP.NET Core Identity. A passkey replaces both the password and the
/// two-step verification code: the browser always asks the person to unlock it (fingerprint, face, PIN), so it is two
/// factors by itself. The screens run in a Blazor circuit, which has no HTTP request: the ceremony is checked against
/// the address the circuit was opened at. Scoped.
/// </summary>
public sealed class AccountPasskeys(UserManager<AppUser> users, IPasskeyHandler<AppUser> handler, PlatformIdentityOptions identity,
    SystemEmailService emails, TimeProvider time, IServiceProvider services, ILogger<AccountPasskeys> logger)
{
    /// <summary>Passkeys an account can have.</summary>
    public const int MaxPerUser = 10;

    /// <summary>Longest passkey name.</summary>
    public const int MaxNameLength = 100;

    /// <summary>The template of the email sent when a passkey is added.</summary>
    public const string AddedEmail = "PasskeyAdded";

    /// <summary>Whether passkeys can be used: local sign-in, a store that keeps them and Sign-in Settings allowing them.</summary>
    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
        => !identity.ExternalSignIn && users.SupportsUserPasskey && await AllowedAsync(cancellationToken);

    private async Task<bool> AllowedAsync(CancellationToken cancellationToken)
        => services.GetService(typeof(SignInSettingsService)) is not SignInSettingsService settings || (await settings.GetAsync(cancellationToken)).AllowPasskeys;

    /// <summary>The template registered with the instance email.</summary>
    public static SystemEmailTemplateDefinition Template() => new(AddedEmail, "Passkey added",
        "A passkey was added to your {{InstanceName}} account",
        "Hello {{UserName}},\n\nThe passkey **{{PasskeyName}}** was added to your {{InstanceName}} account on {{AddedAt}}. It can now be used to sign in without a password.\n\nIf it was not you, sign in, remove it in *My passkeys* and change your password, or contact an administrator straight away.",
        ["PasskeyName", "AddedAt"], typeof(AccountPasskeys).Assembly);

    public async Task<IReadOnlyList<PasskeyEntry>> ListAsync(AppUser user)
    {
        if (!users.SupportsUserPasskey) return [];
        return [.. (await users.GetPasskeysAsync(user)).OrderBy(p => p.CreatedAt)
            .Select(p => new PasskeyEntry(Base64Url(p.CredentialId), string.IsNullOrWhiteSpace(p.Name) ? T("Passkey") : p.Name!, p.CreatedAt, p.IsBackedUp))];
    }

    /// <summary>Starts adding a passkey to the signed-in user.</summary>
    public async Task<PasskeyCeremony> BeginRegistrationAsync(AppUser user, Uri origin)
    {
        await RequireAvailableAsync();
        if ((await users.GetPasskeysAsync(user)).Count >= MaxPerUser)
            throw new PlatformException(T("An account can have at most {0} passkeys: remove one first. ({1})", MaxPerUser, PasskeyErrors.Limit));
        var name = user.Email ?? user.UserName ?? user.Id.ToString();
        var options = await handler.MakeCreationOptionsAsync(new PasskeyUserEntity
        {
            Id = user.Id.ToString(),
            Name = name,
            DisplayName = string.IsNullOrWhiteSpace(user.DisplayName) ? name : user.DisplayName,
        }, Context(origin));
        return new PasskeyCeremony(options.CreationOptionsJson, options.AttestationState ?? throw new InvalidOperationException("No attestation state."), Origin(origin));
    }

    /// <summary>
    /// Checks the browser's new credential and stores it on the user, with a name. Only the user who started the
    /// ceremony can finish it. The person gets an email.
    /// </summary>
    public async Task<PasskeyEntry> CompleteRegistrationAsync(AppUser user, PasskeyCeremony ceremony, string? credentialJson, string? name)
    {
        await RequireAvailableAsync();
        var label = string.IsNullOrWhiteSpace(name) ? T("Passkey") : name.Trim();
        if (label.Length > MaxNameLength)
            throw new FieldValidationException("Name", T("A passkey name can have at most {0} characters. ({1})", MaxNameLength, PasskeyErrors.Limit));
        if (string.IsNullOrEmpty(credentialJson))
            throw Rejected();
        var result = await handler.PerformAttestationAsync(new PasskeyAttestationContext
        {
            HttpContext = Context(ceremony.Origin),
            CredentialJson = credentialJson,
            AttestationState = ceremony.State,
        });
        if (!result.Succeeded)
        {
            logger.LogWarning("A passkey for user {User} was not accepted: {Reason}", user.Id, result.Failure?.Message);
            throw Rejected();
        }
        if (!string.Equals(result.UserEntity.Id, user.Id.ToString(), StringComparison.Ordinal))
            throw Rejected();
        if ((await users.GetPasskeysAsync(user)).Count >= MaxPerUser)
            throw new PlatformException(T("An account can have at most {0} passkeys: remove one first. ({1})", MaxPerUser, PasskeyErrors.Limit));
        var passkey = result.Passkey;
        passkey.Name = label;
        Check(await users.AddOrUpdatePasskeyAsync(user, passkey));
        await NotifyAsync(user, label);
        return new PasskeyEntry(Base64Url(passkey.CredentialId), label, passkey.CreatedAt, passkey.IsBackedUp);
    }

    public async Task RenameAsync(AppUser user, string id, string? name)
    {
        var label = (name ?? string.Empty).Trim();
        if (label.Length is 0 or > MaxNameLength)
            throw new FieldValidationException("Name", T("A passkey name needs between 1 and {0} characters. ({1})", MaxNameLength, PasskeyErrors.Limit));
        var passkey = await users.GetPasskeyAsync(user, FromBase64Url(id)) ?? throw new PlatformException(T("The passkey no longer exists."));
        passkey.Name = label;
        Check(await users.AddOrUpdatePasskeyAsync(user, passkey));
    }

    public async Task RemoveAsync(AppUser user, string id)
        => Check(await users.RemovePasskeyAsync(user, FromBase64Url(id)));

    /// <summary>Removes every passkey of a user (an administrator, for a lost device); returns how many.</summary>
    public async Task<int> RemoveAllAsync(AppUser user)
    {
        if (!users.SupportsUserPasskey) return 0;
        var passkeys = await users.GetPasskeysAsync(user);
        foreach (var passkey in passkeys)
            Check(await users.RemovePasskeyAsync(user, passkey.CredentialId));
        if (passkeys.Count > 0)
            Check(await users.UpdateSecurityStampAsync(user));
        return passkeys.Count;
    }

    /// <summary>Starts signing in with a passkey: the browser offers the passkeys it has for this site.</summary>
    public async Task<PasskeyCeremony> BeginSignInAsync(Uri origin)
    {
        await RequireAvailableAsync();
        var options = await handler.MakeRequestOptionsAsync(null, Context(origin));
        return new PasskeyCeremony(options.RequestOptionsJson, options.AssertionState ?? throw new InvalidOperationException("No assertion state."), Origin(origin));
    }

    /// <summary>
    /// Checks the browser's answer and returns the user it belongs to, who can then be signed in. Throws <c>DF0554</c> if
    /// the passkey is not valid or the account is locked.
    /// </summary>
    public async Task<AppUser> CompleteSignInAsync(PasskeyCeremony ceremony, string? credentialJson)
    {
        await RequireAvailableAsync();
        if (string.IsNullOrEmpty(credentialJson))
            throw Rejected();
        var result = await handler.PerformAssertionAsync(new PasskeyAssertionContext
        {
            HttpContext = Context(ceremony.Origin),
            CredentialJson = credentialJson,
            AssertionState = ceremony.State,
        });
        if (!result.Succeeded)
        {
            logger.LogWarning("A passkey sign-in was not accepted: {Reason}", result.Failure?.Message);
            throw Rejected();
        }
        var user = result.User;
        if (await users.IsLockedOutAsync(user))
            throw Rejected();
        // The signature counter and backup flags are updated on every use.
        Check(await users.AddOrUpdatePasskeyAsync(user, result.Passkey));
        await users.ResetAccessFailedCountAsync(user);
        return user;
    }

    private async Task RequireAvailableAsync()
    {
        if (identity.ExternalSignIn)
            throw new PlatformException(T("People sign in with {0}: their password is managed there.", identity.ProviderName));
        if (!users.SupportsUserPasskey)
            throw new PlatformException(T("This instance cannot store passkeys."));
        if (!await AllowedAsync(CancellationToken.None))
            throw new PlatformException(T("Passkeys are turned off on this instance. ({0})", PasskeyErrors.Limit));
    }

    private async Task NotifyAsync(AppUser user, string name)
    {
        if (string.IsNullOrEmpty(user.Email) || !await emails.IsConfiguredAsync())
            return;
        try
        {
            await emails.SendAsync(AddedEmail, new SystemEmailRecipient(user.Email, user.DisplayName, user.Language), new Dictionary<string, string?>
            {
                ["PasskeyName"] = name,
                ["AddedAt"] = SystemEmailService.WithCulture(user.Language ?? "en", () => time.GetUtcNow().ToString("f", CultureInfo.CurrentUICulture) + " UTC"),
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "The passkey added notice for user {User} could not be queued.", user.Id);
        }
    }

    /// <summary>
    /// The browser's origin must be exactly the address the screen was opened at, outside any frame of another site.
    /// </summary>
    public static ValueTask<bool> ValidateOrigin(PasskeyOriginValidationContext context)
    {
        var request = context.HttpContext.Request;
        var expected = $"{request.Scheme}://{request.Host}";
        return ValueTask.FromResult(!context.CrossOrigin && string.Equals(context.Origin, expected, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The passkey options of the platform (registered by the security services).</summary>
    public static void Configure(IdentityPasskeyOptions options)
    {
        // The browser always asks the person to unlock the passkey, so it counts as two factors, and it is discoverable,
        // so signing in needs no email first.
        options.UserVerificationRequirement = "required";
        options.ResidentKeyRequirement = "required";
        options.ValidateOrigin = ValidateOrigin;
    }

    private static PlatformException Rejected()
        => new(T("The passkey could not be used: it was cancelled, it belongs to another site or account, or the account is locked. ({0})", PasskeyErrors.Rejected));

    /// <summary>The handler checks the browser's origin against the request: here, the address the screen was opened at.</summary>
    private HttpContext Context(Uri origin)
    {
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Scheme = origin.Scheme;
        context.Request.Host = origin.IsDefaultPort ? new HostString(origin.Host) : new HostString(origin.Host, origin.Port);
        return context;
    }

    private static Uri Origin(Uri address) => new(address.GetLeftPart(UriPartial.Authority));

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new PlatformException(string.Join(" ", result.Errors.Select(e => e.Description)));
    }

    internal static string Base64Url(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static byte[] FromBase64Url(string value)
    {
        var text = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(text.PadRight(text.Length + (4 - text.Length % 4) % 4, '='));
    }
}
