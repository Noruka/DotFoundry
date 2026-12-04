using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Identity;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// Códigos de la protección de las cuentas y las sesiones (03/12/2026, auditoría de seguridad S-04, S-05, S-10, S-11 y S-13,
/// tramo <c>DF0390</c>–<c>DF0399</c>). No los produce el compilador.
/// </summary>
public static class AuthenticationErrors
{
    /// <summary>Demasiados intentos fallidos desde la misma dirección IP: espera unos minutos.</summary>
    public const string TooManyAttempts = "DF0390";

    /// <summary>El código de la verificación en dos pasos (o el de recuperación) no es correcto.</summary>
    public const string InvalidTwoFactorCode = "DF0391";

    /// <summary>La contraseña la puso un administrador y hay que cambiarla antes de entrar.</summary>
    public const string MustChangePassword = "DF0392";

    /// <summary><c>DotFoundry:PublicUrl</c> no es una dirección absoluta http(s): el host no arranca.</summary>
    public const string InvalidPublicUrl = "DF0393";

    /// <summary>Un cliente de la API cuyo token ya no vale: el cliente se borró o se le regeneró el secreto.</summary>
    public const string ClientRevoked = "DF0394";
}

/// <summary>
/// Límite de intentos de inicio de sesión por dirección IP (03/12/2026, auditoría S-04): además del bloqueo de la cuenta (diez
/// fallos, cinco minutos), una dirección que falla <see cref="MaxFailures"/> veces en <see cref="Window"/> no puede probar más
/// hasta que pase la ventana, sea con la cuenta que sea; así no se prueban contraseñas contra muchas cuentas. En memoria del
/// proceso (una instancia; ver docs/despliegue.md). Singleton.
/// </summary>
public sealed class LoginThrottle(TimeProvider time)
{
    public const int MaxFailures = 20;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _failures = new(StringComparer.Ordinal);

    /// <summary>Si esa dirección puede intentarlo ahora.</summary>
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

    /// <summary>Anota un intento fallido (contraseña, código o recuperación).</summary>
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
/// Contraseñas puestas por otro y verificación en dos pasos con una app de autenticación (TOTP) sobre ASP.NET Core Identity
/// (03/12/2026, auditoría S-04). Sin tablas nuevas: la marca de «cambiar la contraseña» es un claim del usuario y la clave y
/// los códigos de recuperación, tokens de Identity.
/// </summary>
public sealed class AccountSecurity(UserManager<AppUser> users)
{
    /// <summary>Claim del usuario: la contraseña la puso un administrador (alta o restablecimiento) y hay que cambiarla al entrar.</summary>
    public const string MustChangePasswordClaim = "dotfoundry:must_change_password";

    /// <summary>Códigos de recuperación que se generan al activar la verificación en dos pasos.</summary>
    public const int RecoveryCodes = 10;

    public async Task<bool> MustChangePasswordAsync(AppUser user)
        => (await users.GetClaimsAsync(user)).Any(c => c.Type == MustChangePasswordClaim);

    /// <summary>Marca la contraseña como provisional (la puso otro).</summary>
    public async Task RequirePasswordChangeAsync(AppUser user)
    {
        if (!await MustChangePasswordAsync(user))
            RoleService.Check(await users.AddClaimAsync(user, new Claim(MustChangePasswordClaim, "1")));
    }

    /// <summary>La persona puso la suya: quita la marca.</summary>
    public async Task PasswordChangedAsync(AppUser user)
    {
        var claims = (await users.GetClaimsAsync(user)).Where(c => c.Type == MustChangePasswordClaim).ToList();
        if (claims.Count > 0)
            RoleService.Check(await users.RemoveClaimsAsync(user, claims));
    }

    /// <summary>El código de la app de autenticación o uno de recuperación (que se gasta).</summary>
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

    /// <summary>Empieza a configurar la app: una clave nueva (la anterior deja de valer) y la dirección <c>otpauth://</c> para el QR.</summary>
    public async Task<(string Key, string Uri)> NewAuthenticatorAsync(AppUser user, string issuer)
    {
        RoleService.Check(await users.ResetAuthenticatorKeyAsync(user));
        return await AuthenticatorAsync(user, issuer) ?? throw new InvalidOperationException("The authenticator key was not saved.");
    }

    /// <summary>La clave pendiente de confirmar (configurada y sin activar), o null.</summary>
    public async Task<(string Key, string Uri)?> AuthenticatorAsync(AppUser user, string issuer)
    {
        var key = await users.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(key))
            return null;
        var account = user.Email ?? user.UserName ?? user.Id.ToString();
        var uri = $"otpauth://totp/{UrlEncoder.Default.Encode(issuer)}:{UrlEncoder.Default.Encode(account)}?secret={key}&issuer={UrlEncoder.Default.Encode(issuer)}&digits=6";
        return (Format(key), uri);
    }

    /// <summary>Activa con el primer código de la app; devuelve los códigos de recuperación, o null si el código no vale.</summary>
    public async Task<IReadOnlyList<string>?> EnableTwoFactorAsync(AppUser user, string? code)
    {
        var clean = (code ?? string.Empty).Replace(" ", string.Empty).Replace("-", string.Empty);
        if (!await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, clean))
            return null;
        RoleService.Check(await users.SetTwoFactorEnabledAsync(user, true));
        return [.. await users.GenerateNewTwoFactorRecoveryCodesAsync(user, RecoveryCodes) ?? []];
    }

    /// <summary>Códigos de recuperación nuevos; los anteriores dejan de valer.</summary>
    public async Task<IReadOnlyList<string>> NewRecoveryCodesAsync(AppUser user)
        => [.. await users.GenerateNewTwoFactorRecoveryCodesAsync(user, RecoveryCodes) ?? []];

    /// <summary>Desactiva y olvida la clave: volver a activarla pide escanear otra.</summary>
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
