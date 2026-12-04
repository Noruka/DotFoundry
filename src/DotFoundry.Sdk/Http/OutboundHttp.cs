using DotFoundry.Tables;

namespace DotFoundry.Http;

/// <summary>
/// An external service the extension calls over HTTPS: <c>[assembly: OutboundHost("api.example.com")]</c>, or
/// <c>"*.example.com"</c> for its subdomains. Can be repeated. The <i>Extensions</i> page shows each package's hosts
/// before installing it, like an app's permissions. A name that is not a host (with scheme, path or port) is error <c>DF0127</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class OutboundHostAttribute(string host) : Attribute
{
    public string Host { get; } = host;
}

/// <summary>
/// An extension's HTTP client. An extension does not create its own <see cref="HttpClient"/> (validation rejects it,
/// <c>DF0121</c>): it gets this service through injection and calls with what <see cref="CreateClient"/> returns. The
/// platform only allows HTTPS calls to the hosts that installed extensions declare with <see cref="OutboundHostAttribute"/>,
/// rejects private, <i>loopback</i> and cloud metadata addresses (also when the name resolves to one), does not follow
/// redirects, limits time and response size, and logs each call. A rejected call throws
/// <see cref="OutboundRequestDeniedException"/> (<c>DF0126</c>).
/// </summary>
public interface IOutboundHttp
{
    /// <summary>A ready-to-use client; dispose it when done (connections are reused anyway).</summary>
    HttpClient CreateClient();
}

/// <summary>The platform does not allow the call: undeclared host, no HTTPS, or blocked address (<c>DF0126</c>).</summary>
public sealed class OutboundRequestDeniedException(string message) : PlatformException(message);
