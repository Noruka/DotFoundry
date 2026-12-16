using DotFoundry.Tables;

namespace DotFoundry.Http;

/// <summary>
/// An extension's HTTP client. An extension does not create its own <see cref="HttpClient"/> (validation rejects it,
/// <c>DF0121</c>): it gets this service through injection and calls with what <see cref="CreateClient"/> returns. Any
/// public host can be called without declaring it. The platform requires HTTPS, rejects private, <i>loopback</i> and cloud
/// metadata addresses (also when the name resolves to one, and on every redirect it follows, at most five and never from
/// https to http), limits time and response size, and logs each call. A rejected call throws <see cref="OutboundRequestDeniedException"/> (<c>DF0126</c>).
/// </summary>
public interface IOutboundHttp
{
    /// <summary>A ready-to-use client; dispose it when done (connections are reused anyway).</summary>
    HttpClient CreateClient();
}

/// <summary>The platform does not allow the call: no HTTPS, credentials in the address, or blocked address (<c>DF0126</c>).</summary>
public sealed class OutboundRequestDeniedException(string message) : PlatformException(message);
