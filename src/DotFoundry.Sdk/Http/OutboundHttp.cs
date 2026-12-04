using DotFoundry.Tables;

namespace DotFoundry.Http;

/// <summary>
/// Un servicio externo al que la extensión llama por HTTPS (03/12/2026, punto 3.4 del repaso): <c>[assembly:
/// OutboundHost("api.ejemplo.com")]</c>, o <c>"*.ejemplo.com"</c> para sus subdominios. Se puede repetir. La página
/// <i>Extensions</i> enseña los hosts de cada paquete antes de instalarlo, como los permisos de una app. Un nombre que no es
/// un host (con esquema, ruta o puerto) es el error <c>DF0127</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class OutboundHostAttribute(string host) : Attribute
{
    public string Host { get; } = host;
}

/// <summary>
/// El cliente HTTP de una extensión (03/12/2026). Una extensión no crea su propio <see cref="HttpClient"/> (la validación lo
/// rechaza, <c>DF0121</c>): pide este servicio por inyección y llama con lo que devuelve <see cref="CreateClient"/>. La
/// plataforma solo deja salir por HTTPS a los hosts que declaran las extensiones instaladas con
/// <see cref="OutboundHostAttribute"/>, rechaza las direcciones privadas, de <i>loopback</i> y de metadatos de la nube
/// (también si el nombre resuelve a una), no sigue redirecciones, limita el tiempo y el tamaño de la respuesta y deja cada
/// llamada en el registro. Una llamada rechazada lanza <see cref="OutboundRequestDeniedException"/> (<c>DF0126</c>).
/// </summary>
public interface IOutboundHttp
{
    /// <summary>Un cliente listo para usar; se desecha al terminar (las conexiones se reutilizan igual).</summary>
    HttpClient CreateClient();
}

/// <summary>La plataforma no deja hacer la llamada: host no declarado, sin HTTPS o dirección bloqueada (<c>DF0126</c>).</summary>
public sealed class OutboundRequestDeniedException(string message) : PlatformException(message);
