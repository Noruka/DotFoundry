using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DotFoundry.Runtime.Extensions.Development;

/// <summary>
/// The proof that a request with a developer token comes from the computer the token was issued to. When it signs in,
/// <c>dotnet dotfoundry publish</c> creates an ECDSA P-256 key pair, keeps the private key and sends the public one with
/// the token exchange. Every later request carries <see cref="HeaderName"/>: <c>t=&lt;Unix seconds&gt;;n=&lt;nonce&gt;;s=&lt;signature&gt;</c>,
/// where the signature (IEEE P1363, base64) covers <c>METHOD\npath-and-query\nt\nn</c>. A proof is valid for
/// <see cref="MaxSkew"/> around the server's clock and only once. Singleton.
/// </summary>
public sealed class DeveloperProof(TimeProvider time)
{
    public const string HeaderName = "DotFoundry-Proof";

    public static readonly TimeSpan MaxSkew = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);

    /// <summary>Whether a value is a P-256 public key in SubjectPublicKeyInfo form, base64.</summary>
    public static bool IsPublicKey(string? publicKey)
    {
        if (string.IsNullOrWhiteSpace(publicKey) || publicKey.Length > 200) return false;
        try
        {
            using var key = Import(publicKey);
            return key.KeySize == 256;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return false;
        }
    }

    /// <summary>What is signed for a request.</summary>
    public static string Payload(string method, string pathAndQuery, long timestamp, string nonce)
        => $"{method.ToUpperInvariant()}\n{pathAndQuery}\n{timestamp.ToString(CultureInfo.InvariantCulture)}\n{nonce}";

    /// <summary>
    /// Whether <paramref name="header"/> is a fresh, unused proof for this request signed by <paramref name="publicKey"/>;
    /// otherwise the reason.
    /// </summary>
    public bool Verify(string? header, string? publicKey, string method, string pathAndQuery, out string? reason)
    {
        reason = null;
        if (string.IsNullOrEmpty(publicKey))
        {
            reason = "The token was issued without a key; sign in again with an up-to-date dotnet dotfoundry.";
            return false;
        }
        if (Parse(header) is not var (timestamp, nonce, signature))
        {
            reason = $"The request has no valid {HeaderName} header.";
            return false;
        }
        var now = time.GetUtcNow();
        if ((now - DateTimeOffset.FromUnixTimeSeconds(timestamp)).Duration() > MaxSkew)
        {
            reason = "The proof is too old or from the future: check the computer's clock.";
            return false;
        }
        try
        {
            using var key = Import(publicKey);
            if (!key.VerifyData(Encoding.UTF8.GetBytes(Payload(method, pathAndQuery, timestamp, nonce)), signature, HashAlgorithmName.SHA256))
            {
                reason = "The proof is not signed by the key the token was issued to.";
                return false;
            }
        }
        catch (CryptographicException)
        {
            reason = "The proof cannot be checked.";
            return false;
        }
        foreach (var (key, until) in _seen)
            if (until < now)
                _seen.TryRemove(key, out _);
        if (!_seen.TryAdd(nonce, now + 2 * MaxSkew))
        {
            reason = "The proof was already used.";
            return false;
        }
        return true;
    }

    private static (long Timestamp, string Nonce, byte[] Signature)? Parse(string? header)
    {
        if (string.IsNullOrWhiteSpace(header) || header.Length > 400) return null;
        long? timestamp = null;
        string? nonce = null;
        byte[]? signature = null;
        foreach (var part in header.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=');
            if (equals <= 0) return null;
            var value = part[(equals + 1)..];
            switch (part[..equals])
            {
                case "t" when long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var t):
                    timestamp = t;
                    break;
                case "n" when value.Length is >= 16 and <= 64 && value.All(char.IsAsciiLetterOrDigit):
                    nonce = value;
                    break;
                case "s":
                    try
                    {
                        signature = Convert.FromBase64String(value);
                    }
                    catch (FormatException)
                    {
                        return null;
                    }
                    break;
                default:
                    return null;
            }
        }
        return timestamp is { } ts && nonce is not null && signature is not null ? (ts, nonce, signature) : null;
    }

    private static ECDsa Import(string publicKey)
    {
        var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
        return key;
    }
}
