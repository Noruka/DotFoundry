using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;

namespace DotFoundry.Security.Services;

/// <summary>
/// Un circuito de Blazor no puede escribir la cookie de sesión (no hay respuesta HTTP), así que la pantalla de inicio
/// de sesión comprueba la contraseña y después navega, con recarga completa, a un endpoint que emite la cookie.
/// El puente es un ticket cifrado con Data Protection, de un solo uso y que caduca en un minuto. Lo mismo para salir.
/// </summary>
public sealed class LoginTickets(IDataProtectionProvider protection, IMemoryCache cache)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);
    private readonly ITimeLimitedDataProtector _protector = protection.CreateProtector("DotFoundry.Security.LoginTickets").ToTimeLimitedDataProtector();

    public sealed record Ticket(string Purpose, Guid UserId, bool Persistent, string Nonce);

    public const string SignIn = "signin";
    public const string SignOut = "signout";

    public string Issue(string purpose, Guid userId, bool persistent = false)
        => _protector.Protect($"{purpose}|{userId}|{persistent}|{Guid.NewGuid():N}", Lifetime);

    /// <summary>Abre el ticket; null si es inválido, caducó o ya se usó.</summary>
    public Ticket? Redeem(string? value, string purpose)
    {
        if (string.IsNullOrEmpty(value)) return null;
        string plain;
        try { plain = _protector.Unprotect(value); }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
        var parts = plain.Split('|');
        if (parts.Length != 4 || parts[0] != purpose || !Guid.TryParse(parts[1], out var userId) || !bool.TryParse(parts[2], out var persistent))
            return null;
        var key = $"DotFoundry.Security.LoginTickets:{parts[3]}";
        if (cache.TryGetValue(key, out _))
            return null;
        cache.Set(key, true, Lifetime * 2);
        return new Ticket(purpose, userId, persistent, parts[3]);
    }
}
