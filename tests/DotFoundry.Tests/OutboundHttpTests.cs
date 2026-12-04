using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using DotFoundry.Http;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Runtime.Http;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Llamadas salientes de las extensiones (03/12/2026, punto 3.4 del repaso): solo a los hosts declarados y por HTTPS.</summary>
public class OutboundHttpTests
{
    /// <summary>El servidor de mentira: contesta 200 a todo y cuenta las llamadas que le llegan.</summary>
    private sealed class Echo : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") });
        }
    }

    private static (HttpClient Client, Echo Server) Client(OutboundOptions? options = null, params string[] declared)
    {
        var server = new Echo();
        var handler = new OutboundHostHandler(declared, options ?? new OutboundOptions(), NullLogger.Instance) { InnerHandler = server };
        return (new HttpClient(handler), server);
    }

    [Fact]
    public async Task Only_declared_hosts_over_https_get_through()
    {
        var (client, server) = Client(null, "api.stripe.com", "*.example.com");
        Assert.Equal("ok", await client.GetStringAsync("https://api.stripe.com/v1/charges"));
        Assert.Equal("ok", await client.GetStringAsync("https://eu.api.example.com/x"));
        var undeclared = await Assert.ThrowsAsync<OutboundRequestDeniedException>(() => client.GetStringAsync("https://evil.test/"));
        Assert.Contains(OutboundErrors.Denied, undeclared.Message);
        await Assert.ThrowsAsync<OutboundRequestDeniedException>(() => client.GetStringAsync("http://api.stripe.com/"));
        await Assert.ThrowsAsync<OutboundRequestDeniedException>(() => client.GetStringAsync("https://example.com/"));
        await Assert.ThrowsAsync<OutboundRequestDeniedException>(() => client.GetStringAsync("https://user:pass@api.stripe.com/"));
        await Assert.ThrowsAsync<OutboundRequestDeniedException>(() => client.GetStringAsync("https://169.254.169.254/latest/meta-data"));
        Assert.Equal(2, server.Calls);
    }

    [Fact]
    public void Hosts_are_read_from_the_installed_extensions_and_validated_with_DF0127()
    {
        var assembly = DynamicAssembly.Compile("t.outbound", """
            [assembly: DotFoundry.Http.OutboundHost("api.stripe.com")]
            [assembly: DotFoundry.Http.OutboundHost("*.Example.com")]
            [Table("thing")] public class Thing : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; }
            """, "Outbound");
        Assert.Equal(["api.stripe.com", "*.example.com"], OutboundHosts.Of(MetadataCompiler.Compile(assembly)));

        var bad = DynamicAssembly.Compile("t.badoutbound", """
            [assembly: DotFoundry.Http.OutboundHost("https://api.stripe.com/v1")]
            [assembly: DotFoundry.Http.OutboundHost("api.*.com")]
            [assembly: DotFoundry.Http.OutboundHost("localhost")]
            [Table("thing")] public class Thing : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; }
            """, "BadOutbound");
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(bad));
        Assert.Equal(3, error.Errors.Count(e => e.Code == MetadataErrorCodes.InvalidOutboundHost));
    }

    [Fact]
    public void A_package_cannot_build_its_own_HttpClient()
    {
        var image = DynamicAssembly.CompileBytes("t.ownhttp", """
            [assembly: System.Reflection.AssemblyVersion("1.0.0")]
            namespace OwnHttp;
            [Table("thing")] public class Thing : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; }
            public static class Caller { public static System.Net.Http.HttpClient Make() => new System.Net.Http.HttpClient(); }
            """, "OwnHttp");
        var findings = AssemblyInspector.Inspect(new Dictionary<string, byte[]> { ["OwnHttp"] = image });
        Assert.Contains(findings, f => f.Code == ExtensionSecurityErrors.ForbiddenApi && f.Message.Contains("HttpClient", StringComparison.Ordinal));
    }
}
