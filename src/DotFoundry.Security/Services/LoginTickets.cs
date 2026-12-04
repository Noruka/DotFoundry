using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;

namespace DotFoundry.Security.Services;

/// <summary>
/// A Blazor circuit cannot write the session cookie (there is no HTTP response), so the sign-in screen checks the
/// password and then navigates, with a full reload, to an endpoint that issues the cookie. The bridge is a ticket
/// encrypted with Data Protection, single-use and expiring after one minute. The same applies to signing out.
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

    /// <summary>Opens the ticket; null if it is invalid, expired or already used.</summary>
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
