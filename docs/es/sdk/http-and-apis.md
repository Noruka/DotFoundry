# Llamadas externas y API de .NET permitidas

[English](../../sdk/http-and-apis.md) · **Español**

El código de una extensión se ejecuta dentro de la plataforma con límites: llama a servicios externos por un canal
HTTP controlado y solo usa las API de .NET de una lista permitida. Esta página muestra cómo llamar a un servicio y qué
está disponible.

## Llamadas a servicios externos

Una extensión llama a un servicio de fuera (cobros, un calendario, un transportista) con `IOutboundHttp`, nunca con un
`HttpClient` propio (la validación lo rechaza). Puede llamar a cualquier host público sin declararlo:

```csharp
public sealed class Charges(IOutboundHttp http)
{
    public async Task<string> CreateAsync(StripeSetup setup, decimal amount)
    {
        using var client = http.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", setup.ApiKey);   // ApiKey: campo [Secret]
        var response = await client.PostAsync("https://api.stripe.com/v1/charges", …);
        …
    }
}
```

Solo HTTPS, nada de direcciones privadas, de loopback ni de metadatos de la nube (se comprueba en cada conexión, también
en las redirecciones; como mucho cinco redirecciones, nunca de HTTPS a HTTP), con tiempo y tamaño máximos y cada llamada
en el registro; lo rechazado es `OutboundRequestDeniedException` (`DF0126`). Ver
[seguridad](../security.md#llamadas-salientes-de-las-extensiones).

`IHttpClientFactory` y los clientes tipados también funcionan; cada cliente sigue pasando por ese canal, sea cual sea el
manejador configurado:

```csharp
public sealed class Startup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services)
        => services.AddHttpClient<CarrierClient>(c => c.BaseAddress = new Uri("https://api.example.com/"));
}
```

## API de .NET que puede usar una extensión

El código de una extensión usa las API de .NET de una lista blanca ([seguridad](../security.md#lista-blanca-de-api-de-las-extensiones)):
colecciones, LINQ, texto, JSON y XML sobre flujos, fechas, criptografía, `Task`/`Parallel`, `Regex` (con un tiempo
máximo por defecto de 2 s), flujos y las funciones de texto de `Path`, entre otras. Archivos, procesos, variables de
entorno, hilos, sockets, reflexión que invoca, código inseguro o nativo no están disponibles; el SDK da la alternativa
(`IFileStorage`, `ActionContext.Download`, `IOutboundHttp`, la cola de trabajos). El analizador lo avisa en el editor
(`DF0121`) y `dotnet dotfoundry check` compila y comprueba la extensión y las
bibliotecas que trae.
