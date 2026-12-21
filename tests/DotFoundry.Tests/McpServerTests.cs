using System.Text.Json;
using System.Text.RegularExpressions;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Mcp;
using DotFoundry.Runtime.Telemetry;
using DotFoundry.Testing;
using DotFoundry.Tests.Support;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace DotFoundry.Tests;

/// <summary>
/// The environment's MCP server over the Northwind CRM and Acme API pages: the generated tools, their schemas and
/// annotations, and tool calls going through the API (<c>DF0620</c>–<c>DF0623</c>, signal <c>DFT0014</c>).
/// </summary>
public class McpServerTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly McpScope Production = new("default", "production");

    private async Task<ServiceProvider> StartAsync()
    {
        var provider = PlatformServices.Build(pg, TimeProvider.System, null, [.. SampleExtensionsCompilerTests.Assemblies, typeof(Acme.Customers.Customer).Assembly]);
        await PlatformServices.StartAsync(provider);
        return provider;
    }

    private static async Task<T> WithMcpAsync<T>(ServiceProvider provider, Func<McpService, HttpContext, Task<T>> work)
    {
        await using var scope = provider.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("erp.test");
        return await work(scope.ServiceProvider.GetRequiredService<McpService>(), http);
    }

    private static Task<IReadOnlyList<Tool>> ListAsync(ServiceProvider provider, McpScope? scope = null)
        => WithMcpAsync(provider, (mcp, http) => Task.FromResult(mcp.ListTools(http, scope ?? Production)));

    private static async Task<(bool IsError, JsonElement Json)> CallAsync(ServiceProvider provider, string tool, object? arguments = null)
    {
        var values = arguments is null
            ? null
            : JsonSerializer.SerializeToElement(arguments).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
        var result = await WithMcpAsync(provider, (mcp, http) => mcp.CallAsync(http, Production, tool, values));
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        return (result.IsError == true, JsonDocument.Parse(text).RootElement.Clone());
    }

    private static JsonElement Property(Tool tool, params string[] path)
    {
        var node = tool.InputSchema.GetProperty("properties");
        foreach (var step in path[..^1]) node = node.GetProperty(step).GetProperty("properties");
        return node.GetProperty(path[^1]);
    }

    [Fact]
    public async Task Each_api_page_gets_the_tools_it_allows_with_schemas_and_hints()
    {
        pg.SkipIfUnavailable();
        await using var provider = await StartAsync();
        var tools = (await ListAsync(provider)).ToDictionary(t => t.Name);

        foreach (var name in new[] { "companies_list", "accounts_list", "accounts_get", "accounts_create", "accounts_update", "accounts_delete",
                     "accounts_embedLink", "opportunities_markWon", "opportunities_markLost", "customerSales_list" })
            Assert.True(tools.ContainsKey(name), name);
        // What the page does not allow has no tool: opportunities cannot be deleted, a query is only listed.
        Assert.DoesNotContain("opportunities_delete", tools.Keys);
        Assert.DoesNotContain(tools.Keys, n => n.StartsWith("customerSales_", StringComparison.Ordinal) && n != "customerSales_list");
        Assert.All(tools.Keys, n => Assert.Matches("^[A-Za-z0-9_-]{1,64}$", n));

        var list = tools["accounts_list"];
        Assert.True(list.Annotations!.ReadOnlyHint);
        Assert.Contains("type (one of Prospect, Customer", list.Description);
        Assert.Contains("openPipeline (number, read-only)", list.Description);
        Assert.Contains("contacts, opportunities", Property(list, "expand").GetProperty("description").GetString());

        var create = tools["accounts_create"];
        Assert.Equal(["record"], create.InputSchema.GetProperty("required").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal(100, Property(create, "record", "displayName").GetProperty("maxLength").GetInt32());
        Assert.Contains("Customer", Property(create, "record", "type").GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
        // Read-only properties cannot be written; parts can be created with the record (deep insert).
        Assert.False(create.InputSchema.GetProperty("properties").GetProperty("record").GetProperty("properties").TryGetProperty("openPipeline", out _));
        Assert.Equal("array", Property(create, "record", "contacts").GetProperty("type").GetString());
        Assert.False(create.Annotations!.DestructiveHint);

        Assert.True(tools["accounts_delete"].Annotations!.DestructiveHint);
        Assert.True(tools["opportunities_markWon"].Annotations!.DestructiveHint);
        // An action that only needs Read is read-only.
        Assert.True(tools["accounts_embedLink"].Annotations!.ReadOnlyHint);

        // The address of one API route serves only its tools.
        var scoped = (await ListAsync(provider, Production with { Route = "northwind/crm/v1.0" })).Select(t => t.Name).ToList();
        Assert.Contains("accounts_list", scoped);
        Assert.DoesNotContain("customerSales_list", scoped);
        await Assert.ThrowsAnyAsync<Exception>(() => ListAsync(provider, Production with { Route = "northwind/none/v1.0" }));
    }

    [Fact]
    public async Task Lists_page_with_skip_or_skiptoken_and_take_the_company_by_name_or_id()
    {
        pg.SkipIfUnavailable();
        await using var provider = await StartAsync();

        var companies = (await CallAsync(provider, "companies_list")).Json.GetProperty("value");
        var main = companies.EnumerateArray().Single(c => c.GetProperty("name").GetString() == "Main").GetProperty("id").GetString();

        var first = await CallAsync(provider, "accounts_list", new { company = "Main", filter = "startswith(number,'NW-10')", orderby = "number", select = "number", top = 2, count = true });
        Assert.False(first.IsError, first.Json.ToString());
        Assert.Equal(3, first.Json.GetProperty("count").GetInt32());
        Assert.Equal(2, first.Json.GetProperty("value").GetArrayLength());
        Assert.Equal(2, first.Json.GetProperty("next").GetProperty("skip").GetInt32());
        var second = await CallAsync(provider, "accounts_list", new { company = main, filter = "startswith(number,'NW-10')", orderby = "number", select = "number", top = 2, skip = 2 });
        Assert.Single(second.Json.GetProperty("value").EnumerateArray());
        Assert.False(second.Json.TryGetProperty("next", out _));

        // Without orderby, the next page continues after the last id.
        var page = await CallAsync(provider, "accounts_list", new { company = "main", top = 1, select = new[] { "number" } });
        var token = page.Json.GetProperty("next").GetProperty("skiptoken").GetString();
        Assert.Equal(page.Json.GetProperty("value")[0].GetProperty("id").GetString(), token);
        var after = await CallAsync(provider, "accounts_list", new { company = "Main", top = 1, skiptoken = token });
        Assert.NotEqual(token, after.Json.GetProperty("value")[0].GetProperty("id").GetString());
    }

    [Fact]
    public async Task Writes_and_actions_go_through_the_api_with_its_etags_validation_and_errors()
    {
        pg.SkipIfUnavailable();
        await using var provider = await StartAsync();
        provider.GetRequiredService<TestTelemetry>().Clear();

        var created = await CallAsync(provider, "opportunities_create", new { company = "Main", record = new { title = "MCP deal", accountNumber = "NW-1010", amount = 5000 } });
        Assert.False(created.IsError, created.Json.ToString());
        var id = created.Json.GetProperty("id").GetString();
        Assert.False(created.Json.TryGetProperty("@odata.context", out _));

        var stale = await CallAsync(provider, "opportunities_update", new { company = "Main", id, etag = "W/\"1\"", record = new { amount = 6000 } });
        Assert.True(stale.IsError);
        Assert.Equal(412, stale.Json.GetProperty("status").GetInt32());
        var changed = await CallAsync(provider, "opportunities_update", new { company = "Main", id, etag = created.Json.GetProperty("@odata.etag").GetString(), record = new { amount = 6000 } });
        Assert.Equal(6000, changed.Json.GetProperty("amount").GetDecimal());
        // Without an etag, the update applies to the current version.
        Assert.False((await CallAsync(provider, "opportunities_update", new { company = "Main", id, record = new { amount = 6500 } })).IsError);

        var won = await CallAsync(provider, "opportunities_markWon", new { company = "Main", id });
        Assert.True(won.Json.GetProperty("done").GetBoolean());
        Assert.Equal("Won", (await CallAsync(provider, "opportunities_get", new { company = "Main", id, select = "stage" })).Json.GetProperty("stage").GetString());

        var invalid = await CallAsync(provider, "opportunities_create", new { company = "Main", record = new { title = "Bad", accountNumber = "NOPE-0" } });
        Assert.True(invalid.IsError);
        Assert.Equal(400, invalid.Json.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrEmpty(invalid.Json.GetProperty("error").GetProperty("message").GetString()));

        var account = await CallAsync(provider, "accounts_create", new { company = "Main", record = new { displayName = "MCP Bikes", type = "Prospect", contacts = new[] { new { displayName = "Eva MCP" } } } });
        Assert.False(account.IsError, account.Json.ToString());
        var accountId = account.Json.GetProperty("id").GetString();
        Assert.Equal("Eva MCP", account.Json.GetProperty("contacts")[0].GetProperty("displayName").GetString());
        var contact = account.Json.GetProperty("contacts")[0].GetProperty("id").GetString();
        Assert.True((await CallAsync(provider, "contacts_delete", new { company = "Main", id = contact })).Json.GetProperty("deleted").GetBoolean());
        Assert.True((await CallAsync(provider, "accounts_delete", new { company = "Main", id = accountId })).Json.GetProperty("deleted").GetBoolean());
        Assert.Equal(404, (await CallAsync(provider, "accounts_get", new { company = "Main", id = accountId })).Json.GetProperty("status").GetInt32());

        // Every call is a DFT0014 signal about the page's extension, with the tool and its status.
        var signals = provider.GetRequiredService<TestTelemetry>().WithId(TelemetrySignals.McpToolCalled);
        Assert.Contains(signals, e => e.Dimensions["tool"] == "opportunities_update" && e.Dimensions["status"] == "412" && e.ExtensionId == "northwind.crm");
        Assert.Contains(signals, e => e.Dimensions["tool"] == "opportunities_markWon" && e.Dimensions["operation"] == "action");
    }

    [Fact]
    public async Task Wrong_arguments_and_companies_are_tool_errors_and_an_unknown_tool_is_a_protocol_error()
    {
        pg.SkipIfUnavailable();
        await using var provider = await StartAsync();

        static string Code((bool IsError, JsonElement Json) result)
        {
            Assert.True(result.IsError);
            return result.Json.GetProperty("error").GetProperty("code").GetString()!;
        }
        Assert.Equal(McpErrors.InvalidArguments, Code(await CallAsync(provider, "accounts_get", new { company = "Main", id = "not-an-id" })));
        Assert.Equal(McpErrors.InvalidArguments, Code(await CallAsync(provider, "accounts_get", new { company = "Main" })));
        Assert.Equal(McpErrors.InvalidArguments, Code(await CallAsync(provider, "accounts_list", new { company = "Main", where = "x" })));
        Assert.Equal(McpErrors.InvalidArguments, Code(await CallAsync(provider, "accounts_list", new { company = "Main", top = -1 })));
        Assert.Equal(McpErrors.InvalidArguments, Code(await CallAsync(provider, "accounts_create", new { company = "Main" })));
        Assert.Equal(McpErrors.UnknownCompany, Code(await CallAsync(provider, "accounts_list", new { company = "Nowhere" })));
        // An error of the API comes back as it is, with its status.
        var filter = await CallAsync(provider, "accounts_list", new { company = "Main", filter = "nothing eq 1" });
        Assert.True(filter.IsError);
        Assert.Equal(400, filter.Json.GetProperty("status").GetInt32());

        var unknown = await Assert.ThrowsAsync<McpProtocolException>(() => WithMcpAsync(provider, (mcp, http) => mcp.CallAsync(http, Production, "accounts_fly", null)));
        Assert.Contains(McpErrors.UnknownTool, unknown.Message);
        Assert.Equal(McpErrorCode.InvalidParams, unknown.ErrorCode);

        // With a second company, a call has to say which one.
        await using (var scope = PlatformServices.Session(provider, provider.GetRequiredService<EnvironmentRegistry>().Find("production")!, null))
            await scope.ServiceProvider.GetRequiredService<CompanyService>().CreateAsync("Second", "Second company");
        try
        {
            var required = await CallAsync(provider, "accounts_list", new { top = 1 });
            Assert.Equal(McpErrors.CompanyRequired, Code(required));
            Assert.Contains("Second", required.Json.GetProperty("error").GetProperty("message").GetString());
            Assert.False((await CallAsync(provider, "accounts_list", new { company = "Second company", top = 1 })).IsError);
        }
        finally
        {
            await using var scope = PlatformServices.Session(provider, provider.GetRequiredService<EnvironmentRegistry>().Find("production")!, null);
            await scope.ServiceProvider.GetRequiredService<CompanyService>().DeleteAsync("Second");
        }
    }

    [Fact]
    public void Tool_names_carry_the_route_when_two_routes_publish_the_same_entity_set_and_stay_within_64_characters()
    {
        var model = MetadataCompiler.Compile([DynamicAssembly.Compile("t.mcp", """
            public class Ticket : TableEntity
            {
                [Key, MaxLength(20)] public string No { get; set; } = "";
                [MaxLength(50), ToolTip("What the customer asked for.")] public string Title { get; set; } = "";
            }

            [Page, ApiPage(Publisher = "acme", Group = "support", EntityName = "ticket", EntitySetName = "tickets")]
            public class TicketApi : ApiPage<Ticket>
            {
                protected override void Build(ApiBuilder<Ticket> api) { api.Field(t => t.No); api.Field(t => t.Title); }
            }

            [Page(AboutText = "Support tickets of customers."), ApiPage(Publisher = "acme", Group = "support", Version = "v2.0", EntityName = "ticket", EntitySetName = "tickets")]
            public class TicketApiV2 : ApiPage<Ticket>
            {
                protected override void Build(ApiBuilder<Ticket> api) { api.Field(t => t.No); api.Field(t => t.Title); }
            }
            """, "T.Mcp")]);

        var names = McpCatalog.For(model).Tools.Select(t => t.Name).ToList();
        Assert.Contains("acme_support_v1_0_tickets_list", names);
        Assert.Contains("acme_support_v2_0_tickets_update", names);
        var scoped = McpCatalog.For(model, "acme/support/v2.0").Tools;
        Assert.Contains(scoped, t => t.Name == "tickets_list");
        var description = scoped.Single(t => t.Name == "tickets_list").Definition.Description;
        Assert.StartsWith("Support tickets of customers.", description);
        Assert.Contains("title (text, up to 50): What the customer asked for", description);

        var longName = McpCatalog.ToolName(new string('a', 70) + "_list");
        Assert.Equal(McpCatalog.MaxNameLength, longName.Length);
        Assert.Matches(new Regex("^a+_[0-9a-f]{8}$"), longName);
        Assert.Equal(longName, McpCatalog.ToolName(new string('a', 70) + "_list"));
        Assert.Equal("a_b_c", McpCatalog.ToolName("a.b/c"));
    }
}
