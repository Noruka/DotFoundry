using System.Collections.Concurrent;
using System.Security.Cryptography;
using DotFoundry.Pages;

namespace DotFoundry.Runtime.Actions;

/// <summary>
/// Files an action hands to the browser (<see cref="ActionContext.Download"/>): kept in memory for a few minutes under a
/// random token, for a single download by the same user. The UI navigates to the download with the token
/// (<c>/{tenant}/{environment}/downloads/{token}</c>); nothing is written to storage or the database.
/// </summary>
public sealed class ActionDownloads(TimeProvider time)
{
    /// <summary>How long a file waits for the browser to request it.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>The download path, relative to the environment.</summary>
    public const string Path = "/downloads";

    private sealed record Entry(ActionFile File, Guid UserId, DateTimeOffset Expires);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>Stores the file for <paramref name="userId"/> and returns its address, relative to the environment base.</summary>
    public string Issue(ActionFile file, Guid userId)
    {
        var now = time.GetUtcNow();
        foreach (var expired in _entries.Where(e => e.Value.Expires <= now).Select(e => e.Key).ToList())
            _entries.TryRemove(expired, out _);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        _entries[token] = new Entry(file, userId, now + Lifetime);
        return $"{Path.TrimStart('/')}/{token}";
    }

    /// <summary>The token's file, once and only for whoever requested it; null if it does not exist, expired or belongs to someone else.</summary>
    public ActionFile? Redeem(string token, Guid userId)
    {
        if (!_entries.TryGetValue(token, out var entry) || entry.UserId != userId) return null;
        if (!_entries.TryRemove(token, out _) || entry.Expires <= time.GetUtcNow()) return null;
        return entry.File;
    }
}
