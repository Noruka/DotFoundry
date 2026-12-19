# External calls and allowed .NET APIs

**English** · [Español](../es/sdk/http-and-apis.md)

Extension code runs inside the platform with limits: it calls outside services through a controlled HTTP channel and
uses only the .NET APIs of an allow-list. This page shows how to call a service and what is available.

## Calls to external services

An extension calls an outside service (payments, a calendar, a carrier) with `IOutboundHttp`, never with its own
`HttpClient` (validation rejects it). It can call any public host without declaring it:

```csharp
public sealed class Charges(IOutboundHttp http)
{
    public async Task<string> CreateAsync(StripeSetup setup, decimal amount)
    {
        using var client = http.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", setup.ApiKey);   // ApiKey: [Secret] field
        var response = await client.PostAsync("https://api.stripe.com/v1/charges", …);
        …
    }
}
```

HTTPS only, no private, loopback or cloud metadata addresses (checked on every connection, redirects included; at most
five redirects, never from HTTPS to HTTP), with maximum time and size and every call in the log; what is rejected is `OutboundRequestDeniedException` (`DF0126`). See
[security](../security.md#outbound-calls-from-extensions).

`IHttpClientFactory` and typed clients work too; every client still goes through that channel, whatever handler is
configured:

```csharp
public sealed class Startup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services)
        => services.AddHttpClient<CarrierClient>(c => c.BaseAddress = new Uri("https://api.example.com/"));
}
```

## .NET APIs an extension can use

Extension code uses the .NET APIs of an allow-list ([security](../security.md#extension-api-allow-list)): collections,
LINQ, text, JSON and XML over streams, dates, cryptography, `Task`/`Parallel`, `Regex` (with a 2 s default timeout),
streams and `Path` text functions, among others. Files, processes, environment variables, threads, sockets, reflection
that invokes, unsafe or native code are not available; the SDK gives the alternative (`IFileStorage`,
`ActionContext.Download`, `IOutboundHttp`, the job queue). The analyzer warns about it in the editor (`DF0121`) and
`dotnet dotfoundry check` builds and checks the extension and the libraries it brings.
