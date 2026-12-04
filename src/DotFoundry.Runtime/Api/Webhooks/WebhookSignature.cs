using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DotFoundry.Runtime.Api.Webhooks;

/// <summary>
/// The signature of change notifications. Each notification carries:
/// <list type="bullet">
/// <item><c>X-DotFoundry-Timestamp</c>: Unix seconds when it was sent.</item>
/// <item><c>X-DotFoundry-Signature</c>: <c>v1=</c> followed by the hex HMAC-SHA256 of <c>{timestamp}.{body}</c>, keyed with
/// the <c>signingSecret</c> returned when the subscription was created.</item>
/// </list>
/// The receiver recomputes the signature over the body as received, compares it in constant time and rejects
/// notifications older than five minutes (so a captured one cannot be replayed). <c>clientState</c> is still sent, but it
/// is no longer the only proof.
/// </summary>
public static class WebhookSignature
{
    public const string TimestampHeader = "X-DotFoundry-Timestamp";
    public const string SignatureHeader = "X-DotFoundry-Signature";

    /// <summary>A new key: 32 random bytes in base64url.</summary>
    public static string NewSecret() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The signature of a body at a point in time.</summary>
    public static string Compute(string secret, byte[] body, long timestamp)
    {
        var prefix = Encoding.UTF8.GetBytes(timestamp.ToString(CultureInfo.InvariantCulture) + ".");
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), prefix.Concat(body).ToArray());
        return "v1=" + Convert.ToHexStringLower(hash);
    }

    public static void Sign(HttpRequestMessage request, string secret, byte[] body, DateTimeOffset now)
    {
        var timestamp = now.ToUnixTimeSeconds();
        request.Headers.Add(TimestampHeader, timestamp.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add(SignatureHeader, Compute(secret, body, timestamp));
    }
}
