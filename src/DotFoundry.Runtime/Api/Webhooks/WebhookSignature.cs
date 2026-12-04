using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DotFoundry.Runtime.Api.Webhooks;

/// <summary>
/// La firma de los avisos de cambios (03/12/2026, auditoría S-08). Cada aviso lleva:
/// <list type="bullet">
/// <item><c>X-DotFoundry-Timestamp</c>: segundos Unix del envío.</item>
/// <item><c>X-DotFoundry-Signature</c>: <c>v1=</c> y el HMAC-SHA256 en hexadecimal de <c>{timestamp}.{cuerpo}</c>, con la clave
/// <c>signingSecret</c> que devolvió la creación de la suscripción.</item>
/// </list>
/// El receptor recalcula la firma con el cuerpo tal como llegó, la compara en tiempo constante y rechaza los avisos de más de
/// cinco minutos (así no se reenvía uno capturado). <c>clientState</c> sigue llegando, pero ya no es la única prueba.
/// </summary>
public static class WebhookSignature
{
    public const string TimestampHeader = "X-DotFoundry-Timestamp";
    public const string SignatureHeader = "X-DotFoundry-Signature";

    /// <summary>Una clave nueva: 32 bytes aleatorios en base64url.</summary>
    public static string NewSecret() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>La firma de un cuerpo en un momento.</summary>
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
