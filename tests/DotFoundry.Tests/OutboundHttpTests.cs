using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using DotFoundry.Http;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Runtime.Http;
using DotFoundry.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;

namespace DotFoundry.Tests;

/// <summary>Outbound calls from extensions: only to declared hosts and over HTTPS.</summary>
public class OutboundHttpTests
{
    /// <summary>The fake server: answers 200 to everything and counts the calls it receives.</summary>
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

    [Fact]
    public async Task Clients_from_the_extension_factory_go_through_the_outbound_channel()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.factoryhttp", """
            [assembly: DotFoundry.Http.OutboundHost("api.example.com")]
            [Table("thing")] public class Thing : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; }
            """, "FactoryHttp"));
        var bypass = new Echo();
        // What an extension would write to reach the network its own way: a primary handler of its own.
        await using var extensions = Runtime.Extensibility.ExtensionServiceProvider.Build(model, NullLoggerFactory.Instance, TimeProvider.System,
            services => services.AddHttpClient("mine").ConfigurePrimaryHttpMessageHandler(() => bypass));
        var server = new Echo();
        var host = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        host.AddSingleton<Microsoft.Extensions.Logging.ILoggerFactory>(NullLoggerFactory.Instance);
        host.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(Microsoft.Extensions.Logging.Logger<>));
        host.AddSingleton<DotFoundry.Data.IMetadataModelProvider>(new DotFoundry.Data.MetadataModelProvider(model));
        host.AddDotFoundryOutboundHttp(new OutboundOptions());
        host.AddHttpClient(OutboundOptions.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => server);
        await using var hostServices = host.BuildServiceProvider();
        await using var scope = hostServices.CreateAsyncScope();
        var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<DotFoundry.Data.PlatformDbContext>().UseNpgsql("Host=localhost").Options;
        await using var db = new DotFoundry.Data.PlatformDbContext(options, new DotFoundry.Data.MetadataModelProvider(model));
        await using var execution = Runtime.Extensibility.ExtensionExecution.Begin(db, scope.ServiceProvider, extensions);

        var factory = (IHttpClientFactory)execution.GetRequiredService(typeof(IHttpClientFactory));
        var client = factory.CreateClient("mine");
        Assert.Equal("ok", await client.GetStringAsync("https://api.example.com/x", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<OutboundRequestDeniedException>(() => client.GetStringAsync("https://evil.test/", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<OutboundRequestDeniedException>(() => factory.CreateClient().GetStringAsync("https://169.254.169.254/", TestContext.Current.CancellationToken));
        Assert.Equal(1, server.Calls);
        Assert.Equal(0, bypass.Calls);
    }
}
