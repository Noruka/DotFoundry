using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Northwind.Crm;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Api;
using DotFoundry.Runtime.Environments;
using DotFoundry.Security;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>API pages: what the compiler accepts and rejects (<c>DF0086</c>).</summary>
public class ApiPageCompilerTests
{
    private const string Tables = """
        [Table("item")] public class Item : TableEntity
        {
            [Key, Field("no")] public string No { get; set; } = "";
            [Field("description")] public string Description { get; set; } = "";
            [Field("price")] public decimal Price { get; set; }
        }
        """;

    private static IReadOnlyList<MetadataError> Errors(string code)
        => Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.api", Tables + code))).Errors;

    [Fact]
    public void An_api_page_publishes_its_fields_with_id_first_and_camel_case_names()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.api", Tables + """
            [Page, DotFoundry.Pages.ApiPage(Publisher = "acme", Group = "sales", EntityName = "item", EntitySetName = "items", DeleteAllowed = false)]
            public class ItemApi : DotFoundry.Pages.ApiPage<Item>
            {
                protected override void Build(DotFoundry.Pages.ApiBuilder<Item> api)
                {
                    api.Field(i => i.No).Name("number");
                    api.Field(i => i.Description);
                    api.Field(i => i.Price).ReadOnly();
                }
            }
            """));
        var api = model.Pages.Single(p => p.Api is not null).Api!;
        Assert.Equal("acme/sales/v1.0", api.Route);
        // id (SystemId) always first and the last-modified time always last.
        Assert.Equal(["id", "number", "description", "price", "lastModifiedDateTime"], api.Fields.Select(f => f.Name));
        Assert.False(api.Fields[0].Writable);   // id = SystemId
        Assert.True(api.Fields[1].Writable);
        Assert.False(api.Fields[3].Writable);
        Assert.False(api.Fields[4].Writable);
        Assert.False(api.DeleteAllowed);
        Assert.True(api.WebhooksAllowed);
    }

    [Fact]
    public void LastModifiedDateTime_is_reserved_and_pages_can_refuse_webhooks()
    {
        var errors = Errors("""
            [Page, DotFoundry.Pages.ApiPage(Publisher = "acme", Group = "sales", EntityName = "item", EntitySetName = "items")]
            public class ItemApi : DotFoundry.Pages.ApiPage<Item>
            {
                protected override void Build(DotFoundry.Pages.ApiBuilder<Item> api) => api.Field(i => i.Description).Name("lastModifiedDateTime");
            }
            """);
        Assert.Contains(errors, e => e.Code == MetadataErrorCodes.InvalidApiPage && e.Message.Contains("lastModifiedDateTime"));

        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.api", Tables + """
            [Page, DotFoundry.Pages.ApiPage(Publisher = "acme", Group = "sales", EntityName = "item", EntitySetName = "items", WebhooksAllowed = false)]
            public class ItemApi : DotFoundry.Pages.ApiPage<Item>
            {
                protected override void Build(DotFoundry.Pages.ApiBuilder<Item> api) => api.Field(i => i.Description);
            }
            """));
        Assert.False(model.Pages.Single(p => p.Api is not null).Api!.WebhooksAllowed);
    }

    [Fact]
    public void Wrong_names_versions_and_duplicate_sets_are_DF0086()
    {
        var errors = Errors("""
            [Page, DotFoundry.Pages.ApiPage(Publisher = "Acme", Group = "sales", Version = "1", EntityName = "item", EntitySetName = "items")]
            public class ItemApi : DotFoundry.Pages.ApiPage<Item>
            {
                protected override void Build(DotFoundry.Pages.ApiBuilder<Item> api) => api.Field(i => i.No).Name("no-number");
            }
            [Page, DotFoundry.Pages.ApiPage(Publisher = "acme", Group = "sales", EntityName = "item", EntitySetName = "items")]
            public class ItemApiA : DotFoundry.Pages.ApiPage<Item>
            {
                protected override void Build(DotFoundry.Pages.ApiBuilder<Item> api) => api.Field(i => i.No);
            }
            [Page, DotFoundry.Pages.ApiPage(Publisher = "acme", Group = "sales", EntityName = "item", EntitySetName = "items")]
            public class ItemApiB : DotFoundry.Pages.ApiPage<Item>
            {
                protected override void Build(DotFoundry.Pages.ApiBuilder<Item> api) => api.Field(i => i.No);
            }
            """);
        Assert.All(errors, e => Assert.Equal(MetadataErrorCodes.InvalidApiPage, e.Code));
        Assert.Contains(errors, e => e.Message.Contains("Publisher 'Acme'"));
        Assert.Contains(errors, e => e.Message.Contains("Version '1'"));
        Assert.Contains(errors, e => e.Message.Contains("'no-number'"));
        Assert.Contains(errors, e => e.Message.Contains("items") && e.Message.Contains("ItemApiB"));
    }

    [Fact]
    public void A_service_enabled_action_must_work_on_one_record_and_a_part_must_be_an_api_page()
    {
        var errors = Errors("""
            [Page] public class ItemList : DotFoundry.Pages.ListPage<Item>
            {
                protected override void Build(DotFoundry.Pages.ListBuilder<Item> list) => list.Column(i => i.No);
            }
            [Page, DotFoundry.Pages.ApiPage(Publisher = "acme", Group = "sales", EntityName = "item", EntitySetName = "items")]
            public class ItemApi : DotFoundry.Pages.ApiPage<Item>
            {
                protected override void Build(DotFoundry.Pages.ApiBuilder<Item> api)
                {
                    api.Field(i => i.No);
                    api.Part<ItemList>("others").Link<Item>(i => i.No, i => i.No);
                }

                [DotFoundry.Pages.PageAction("Reprice"), DotFoundry.Pages.ServiceEnabled]
                public void Reprice(System.Linq.IQueryable<Item> selected) { }
            }
            """);
        Assert.All(errors, e => Assert.Equal(MetadataErrorCodes.InvalidApiPage, e.Code));
        Assert.Contains(errors, e => e.Message.Contains("Reprice"));
        Assert.Contains(errors, e => e.Message.Contains("ItemList"));
    }
}

/// <summary>
/// The OData service over the <c>Northwind.Crm</c> API pages: queries, writes, actions, errors and permissions.
/// </summary>
public class ApiServiceTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string Route = "northwind/crm/v1.0";

    private sealed record Response(int Status, string Text, IHeaderDictionary Headers)
    {
        public JsonElement Json => JsonDocument.Parse(Text).RootElement;
    }

    private static async Task<Response> SendAsync(ServiceProvider provider, string method, string path, object? body = null, string? ifMatch = null, string tenant = "default", System.Security.Claims.ClaimsPrincipal? user = null)
    {
        await using var scope = provider.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        if (user is not null) http.User = user;
        var query = path.IndexOf('?');
        var resource = query < 0 ? path : path[..query];
        http.Request.Method = method;
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("erp.test");
        http.Request.Path = $"/{tenant}/production/api/{Route}/{resource}";
        if (query >= 0) http.Request.QueryString = new QueryString(path[query..]);
        if (body is not null)
        {
            http.Request.ContentType = "application/json";
            http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body as string ?? JsonSerializer.Serialize(body)));
        }
        if (ifMatch is not null) http.Request.Headers.IfMatch = ifMatch;
        var output = new MemoryStream();
        http.Response.Body = output;
        await scope.ServiceProvider.GetRequiredService<ApiService>().HandleAsync(http, tenant, "production", "northwind", "crm", "v1.0", resource);
        return new Response(http.Response.StatusCode, Encoding.UTF8.GetString(output.ToArray()), http.Response.Headers);
    }

    private async Task<(ServiceProvider Provider, string Company)> StartAsync(Action<IServiceCollection>? configure = null)
    {
        var provider = PlatformServices.Build(pg, TimeProvider.System, configure, SampleExtensionsCompilerTests.Assemblies);
        await PlatformServices.StartAsync(provider);
        var companies = await SendAsync(provider, "GET", "companies");
        Assert.Equal(200, companies.Status);
        var main = companies.Json.GetProperty("value").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "Main");
        return (provider, $"companies({main.GetProperty("id").GetString()})");
    }

    [Fact]
    public async Task A_query_is_published_read_only()
    {
        pg.SkipIfUnavailable();
        var provider = PlatformServices.Build(pg, TimeProvider.System, null, [.. SampleExtensionsCompilerTests.Assemblies, typeof(Acme.Customers.Customer).Assembly]);
        await PlatformServices.StartAsync(provider);
        await using var _ = provider;
        var companies = await SendAsync(provider, "GET", "companies");
        var main = companies.Json.GetProperty("value").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "Main");
        var company = $"companies({main.GetProperty("id").GetString()})";

        async Task<Response> Sales(string method, string path, object? body = null)
        {
            await using var scope = provider.CreateAsyncScope();
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            var query = path.IndexOf('?');
            var resource = query < 0 ? path : path[..query];
            http.Request.Method = method;
            http.Request.Scheme = "https";
            http.Request.Host = new HostString("erp.test");
            http.Request.Path = $"/default/production/api/acme/sales/v1.0/{resource}";
            if (query >= 0) http.Request.QueryString = new QueryString(path[query..]);
            if (body is not null)
            {
                http.Request.ContentType = "application/json";
                http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body)));
            }
            var output = new MemoryStream();
            http.Response.Body = output;
            await scope.ServiceProvider.GetRequiredService<ApiService>().HandleAsync(http, "default", "production", "acme", "sales", "v1.0", resource);
            return new Response(http.Response.StatusCode, Encoding.UTF8.GetString(output.ToArray()), http.Response.Headers);
        }

        // Declarative queries: GET with $filter, $orderby and $count; writes return 405.
        var rows = await Sales("GET", $"{company}/customerSales?$orderby=amount desc&$count=true");
        Assert.Equal(200, rows.Status);
        Assert.True(rows.Json.GetProperty("@odata.count").GetInt32() >= 0);
        Assert.Equal(405, (await Sales("POST", $"{company}/customerSales", new { customerNumber = "X", year = 2026 })).Status);
    }

    [Fact]
    public async Task The_service_document_and_metadata_describe_the_published_pages()
    {
        pg.SkipIfUnavailable();
        var (provider, _) = await StartAsync();
        await using var _ = provider;

        var service = await SendAsync(provider, "GET", "");
        Assert.Equal(["companies", "accounts", "contacts", "opportunities"], service.Json.GetProperty("value").EnumerateArray().Select(v => v.GetProperty("name").GetString()));

        var metadata = await SendAsync(provider, "GET", "$metadata");
        Assert.Equal(200, metadata.Status);
        Assert.Contains("<EntityType Name=\"account\">", metadata.Text);
        Assert.Contains("<NavigationProperty Name=\"contacts\" Type=\"Collection(DotFoundry.contact)\"", metadata.Text);
        Assert.Contains("<Action Name=\"markWon\" IsBound=\"true\">", metadata.Text);
        Assert.Contains("<EnumType Name=\"OpportunityStage\">", metadata.Text);
        Assert.Contains("<EntitySet Name=\"opportunities\" EntityType=\"DotFoundry.opportunity\"", metadata.Text);

        var unknown = await SendAsync(provider, "GET", "", tenant: "contoso");
        Assert.Equal(404, unknown.Status);
        Assert.Equal("NotFound", unknown.Json.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Collections_filter_sort_select_count_page_and_expand()
    {
        pg.SkipIfUnavailable();
        var (provider, company) = await StartAsync();
        await using var _ = provider;

        // Order-independent: other tests in the class create accounts (employees gt 0 excludes them) and markWon turns
        // CT-2000 into a customer, so filter on something none of them changes.
        var filtered = await SendAsync(provider, "GET", $"{company}/accounts?$filter=type ne 'Partner' and contains(displayName,'o') and employees gt 0 and employees lt 2000 and country ne 'ES'&$orderby=number desc&$select=number,displayName&$count=true");
        Assert.Equal(200, filtered.Status);
        Assert.Equal(2, filtered.Json.GetProperty("@odata.count").GetInt32());
        var rows = filtered.Json.GetProperty("value").EnumerateArray().ToList();
        Assert.Equal(["FB-3000", "CT-2000"], rows.Select(r => r.GetProperty("number").GetString()));
        Assert.Equal(["id", "number", "displayName"], rows[0].EnumerateObject().Select(p => p.Name));
        Assert.EndsWith($"$metadata#{company}/accounts(id,number,displayName)", filtered.Json.GetProperty("@odata.context").GetString());

        var paged = await SendAsync(provider, "GET", $"{company}/accounts?$orderby=number&$top=4");
        Assert.Equal(4, paged.Json.GetProperty("value").GetArrayLength());
        Assert.False(paged.Json.TryGetProperty("@odata.nextLink", out var _));

        // Without $orderby, paging is by SystemId: the next page starts after the last row seen ($skiptoken).
        var all = (await SendAsync(provider, "GET", $"{company}/accounts?$select=number")).Json.GetProperty("value").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).ToList();
        Assert.Equal(all.Order(), all);
        var after = await SendAsync(provider, "GET", $"{company}/accounts?$select=number&$skiptoken={all[1]}");
        Assert.Equal(all.Skip(2), after.Json.GetProperty("value").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()));
        Assert.Equal(400, (await SendAsync(provider, "GET", $"{company}/accounts?$orderby=number&$skiptoken={all[1]}")).Status);

        var numbers = await SendAsync(provider, "GET", $"{company}/accounts?$filter=employees ge 640 and city in ('Seattle','Madrid','Boston') and email eq null&$orderby=employees");
        Assert.Equal(["NW-1010", "CT-2000", "NW-1000"], numbers.Json.GetProperty("value").EnumerateArray().Select(r => r.GetProperty("number").GetString()));

        var expanded = await SendAsync(provider, "GET", $"{company}/accounts?$filter=number eq 'NW-1010'&$expand=contacts,opportunities");
        var account = expanded.Json.GetProperty("value")[0];
        Assert.Equal("Maria Garcia", account.GetProperty("contacts")[0].GetProperty("displayName").GetString());
        Assert.Equal("Negotiation", account.GetProperty("opportunities")[0].GetProperty("stage").GetString());
        Assert.Equal(48000m, account.GetProperty("openPipeline").GetDecimal());

        var bad = await SendAsync(provider, "GET", $"{company}/accounts?$filter=nothing eq 1");
        Assert.Equal(400, bad.Status);
        var unsupported = await SendAsync(provider, "GET", $"{company}/accounts?$apply=groupby((type))");
        Assert.Equal(400, unsupported.Status);
    }

    [Fact]
    public async Task Records_are_created_changed_with_their_etag_and_deleted()
    {
        pg.SkipIfUnavailable();
        var (provider, company) = await StartAsync();
        await using var _ = provider;

        // No number: the series assigns it, as on the card.
        var created = await SendAsync(provider, "POST", $"{company}/accounts", new { displayName = "Tailspin Toys", type = "Customer", employees = 12, city = "Oslo" });
        Assert.Equal(201, created.Status);
        var id = created.Json.GetProperty("id").GetString();
        var number = created.Json.GetProperty("number").GetString();
        Assert.StartsWith("NW-5", number);
        Assert.EndsWith($"/{company}/accounts({id})", created.Headers.Location.ToString());
        var etag = created.Json.GetProperty("@odata.etag").GetString()!;

        var read = await SendAsync(provider, "GET", $"{company}/accounts({id})");
        Assert.Equal("Tailspin Toys", read.Json.GetProperty("displayName").GetString());
        Assert.Equal(etag, read.Headers.ETag.ToString());

        Assert.Equal(428, (await SendAsync(provider, "PATCH", $"{company}/accounts({id})", new { city = "Bergen" })).Status);
        var changed = await SendAsync(provider, "PATCH", $"{company}/accounts({id})", new { city = "Bergen", employees = 15 }, etag);
        Assert.Equal(200, changed.Status);
        Assert.Equal("Bergen", changed.Json.GetProperty("city").GetString());
        Assert.NotEqual(etag, changed.Json.GetProperty("@odata.etag").GetString());
        var stale = await SendAsync(provider, "PATCH", $"{company}/accounts({id})", new { city = "Tromsø" }, etag);
        Assert.Equal(412, stale.Status);

        var readOnly = await SendAsync(provider, "PATCH", $"{company}/accounts({id})", new { openPipeline = 5 }, "*");
        Assert.Equal(400, readOnly.Status);
        Assert.Equal("openPipeline", readOnly.Json.GetProperty("error").GetProperty("target").GetString());
        var wrongValue = await SendAsync(provider, "PATCH", $"{company}/accounts({id})", new { type = "Friend" }, "*");
        Assert.Equal(400, wrongValue.Status);
        Assert.Contains("Prospect", wrongValue.Json.GetProperty("error").GetProperty("message").GetString());
        // Changing the key renames the row; restore it for the other tests.
        var key = await SendAsync(provider, "PATCH", $"{company}/accounts({id})", new { number = "X-1", city = "Bergen" }, "*");
        Assert.Equal(200, key.Status);
        Assert.Equal("X-1", key.Json.GetProperty("number").GetString());
        Assert.Equal("Bergen", key.Json.GetProperty("city").GetString());
        var back = await SendAsync(provider, "PATCH", $"{company}/accounts({id})", new { number }, "*");
        Assert.Equal(200, back.Status);
        Assert.Equal(number, back.Json.GetProperty("number").GetString());

        // A row of the part is created through the navigation: it inherits the link to the account.
        var contact = await SendAsync(provider, "POST", $"{company}/accounts({id})/contacts", new { displayName = "Ingrid Lund", decisionMaker = true });
        Assert.Equal(201, contact.Status);
        Assert.Equal(number, contact.Json.GetProperty("accountNumber").GetString());
        var contacts = await SendAsync(provider, "GET", $"{company}/accounts({id})/contacts");
        Assert.Equal(["Ingrid Lund"], contacts.Json.GetProperty("value").EnumerateArray().Select(c => c.GetProperty("displayName").GetString()));

        Assert.Equal(204, (await SendAsync(provider, "DELETE", $"{company}/accounts({id})", ifMatch: "*")).Status);
        Assert.Equal(404, (await SendAsync(provider, "GET", $"{company}/accounts({id})")).Status);
        // The contact's link is cleared (OnDelete = SetNull): it still exists, without an account.
        var orphan = await SendAsync(provider, "GET", $"{company}/contacts({contact.Json.GetProperty("id").GetString()})");
        Assert.Equal(JsonValueKind.Null, orphan.Json.GetProperty("accountNumber").ValueKind);
    }

    [Fact]
    public async Task Service_enabled_actions_run_like_the_page_and_page_settings_limit_writes()
    {
        pg.SkipIfUnavailable();
        var (provider, company) = await StartAsync();
        await using var _ = provider;

        var deal = (await SendAsync(provider, "GET", $"{company}/opportunities?$filter=number eq 'CT-2000-001'")).Json.GetProperty("value")[0];
        var id = deal.GetProperty("id").GetString();
        var won = await SendAsync(provider, "POST", $"{company}/opportunities({id})/DotFoundry.markWon");
        Assert.Equal(204, won.Status);
        var after = await SendAsync(provider, "GET", $"{company}/opportunities({id})");
        Assert.Equal("Won", after.Json.GetProperty("stage").GetString());
        Assert.True(after.Json.GetProperty("closed").GetBoolean());
        var account = await SendAsync(provider, "GET", $"{company}/accounts?$filter=number eq 'CT-2000'&$select=type");
        Assert.Equal("Customer", account.Json.GetProperty("value")[0].GetProperty("type").GetString());

        Assert.Equal(404, (await SendAsync(provider, "POST", $"{company}/opportunities({id})/DotFoundry.explode")).Status);
        Assert.Equal(405, (await SendAsync(provider, "DELETE", $"{company}/opportunities({id})", ifMatch: "*")).Status);
    }

    [Fact]
    public async Task A_deep_insert_creates_the_record_and_its_parts_in_one_transaction()
    {
        pg.SkipIfUnavailable();
        var (provider, company) = await StartAsync();
        await using var _ = provider;
        var before = (await SendAsync(provider, "GET", $"{company}/accounts?$count=true&$top=0")).Json.GetProperty("@odata.count").GetInt32();

        // The series assigns the account number on insert: the contacts inherit it through the link.
        var created = await SendAsync(provider, "POST", $"{company}/accounts", new
        {
            displayName = "Wingtip Toys",
            type = "Prospect",
            contacts = new object[] { new { displayName = "Ana Ruiz", decisionMaker = true }, new { displayName = "Leo Gil" } },
        });
        Assert.Equal(201, created.Status);
        var number = created.Json.GetProperty("number").GetString();
        var contacts = created.Json.GetProperty("contacts").EnumerateArray().ToList();
        Assert.Equal(["Ana Ruiz", "Leo Gil"], contacts.Select(c => c.GetProperty("displayName").GetString()));
        Assert.All(contacts, c => Assert.Equal(number, c.GetProperty("accountNumber").GetString()));
        var stored = await SendAsync(provider, "GET", $"{company}/accounts({created.Json.GetProperty("id").GetString()})/contacts");
        Assert.Equal(2, stored.Json.GetProperty("value").GetArrayLength());

        // An invalid line rolls everything back: neither the account nor the first contact remain.
        var failed = await SendAsync(provider, "POST", $"{company}/accounts", new
        {
            displayName = "Fourth Coffee",
            contacts = new object[] { new { displayName = "Kim Abercrombie" }, new { displayName = "Bad", unknown = 1 } },
        });
        Assert.Equal(400, failed.Status);
        Assert.Equal(before + 1, (await SendAsync(provider, "GET", $"{company}/accounts?$count=true&$top=0")).Json.GetProperty("@odata.count").GetInt32());
        Assert.Equal(0, (await SendAsync(provider, "GET", $"{company}/contacts?$filter=displayName eq 'Kim Abercrombie'")).Json.GetProperty("value").GetArrayLength());
        Assert.Equal(400, (await SendAsync(provider, "POST", $"{company}/accounts", new { displayName = "X", contacts = new { displayName = "Not an array" } })).Status);
    }

    [Fact]
    public async Task A_json_field_is_written_whole_and_filtered_by_its_keys()
    {
        pg.SkipIfUnavailable();
        var (provider, company) = await StartAsync();
        await using var _ = provider;

        Assert.Contains("<Property Name=\"attributes\" Type=\"DotFoundry.jsonObject\"", (await SendAsync(provider, "GET", "$metadata")).Text);
        var created = await SendAsync(provider, "POST", $"{company}/accounts", new { displayName = "Proseware", attributes = new { segment = "SMB", source = new { system = "ERP" } } });
        Assert.Equal(201, created.Status);
        Assert.Equal("ERP", created.Json.GetProperty("attributes").GetProperty("source").GetProperty("system").GetString());
        await SendAsync(provider, "POST", $"{company}/accounts", new { displayName = "Litware", attributes = new { segment = "Enterprise" } });

        var smb = await SendAsync(provider, "GET", $"{company}/accounts?$filter=attributes/segment eq 'SMB'&$select=displayName");
        Assert.True(smb.Status == 200, smb.Text);
        Assert.Equal(["Proseware"], smb.Json.GetProperty("value").EnumerateArray().Select(a => a.GetProperty("displayName").GetString()));
        var nested = await SendAsync(provider, "GET", $"{company}/accounts?$filter=attributes/source/system eq 'ERP' or startswith(attributes/segment, 'Ent')&$orderby=attributes/segment");
        Assert.Equal(["Litware", "Proseware"], nested.Json.GetProperty("value").EnumerateArray().Select(a => a.GetProperty("displayName").GetString()));
    }

    [Fact]
    public async Task A_text_longer_than_its_max_length_is_a_400_on_its_field_and_the_metadata_says_the_length()
    {
        pg.SkipIfUnavailable();
        var (provider, company) = await StartAsync();
        await using var _ = provider;

        Assert.Contains("<Property Name=\"city\" Type=\"Edm.String\" MaxLength=\"60\"", (await SendAsync(provider, "GET", "$metadata")).Text);
        var tooLong = new string('x', 61);
        var created = await SendAsync(provider, "POST", $"{company}/accounts", new { displayName = "Long City", type = "Customer", city = tooLong });
        Assert.Equal(400, created.Status);
        Assert.Equal("ValidationFailed", created.Json.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("city", created.Json.GetProperty("error").GetProperty("target").GetString());
        Assert.StartsWith("The length of the string is 61, but it must be less than or equal to 60 characters.", created.Json.GetProperty("error").GetProperty("message").GetString());

        var id = (await SendAsync(provider, "GET", $"{company}/accounts?$top=1")).Json.GetProperty("value")[0].GetProperty("id").GetString();
        var read = await SendAsync(provider, "GET", $"{company}/accounts({id})");
        var changed = await SendAsync(provider, "PATCH", $"{company}/accounts({id})", new { city = tooLong }, read.Headers.ETag.ToString());
        Assert.Equal(400, changed.Status);
        Assert.Equal("city", changed.Json.GetProperty("error").GetProperty("target").GetString());
    }

    [Fact]
    public async Task Service_enabled_actions_take_their_options_as_parameters()
    {
        pg.SkipIfUnavailable();
        var (provider, company) = await StartAsync();
        await using var _ = provider;

        var metadata = await SendAsync(provider, "GET", "$metadata");
        Assert.Contains("<Parameter Name=\"closedOn\" Type=\"Edm.Date\"", metadata.Text);

        // Own opportunities: the seeded ones are read by other tests in the class, which share the database.
        var deal = (await SendAsync(provider, "POST", $"{company}/opportunities", new { title = "Lost deal", accountNumber = "FB-3000", amount = 1000 })).Json;
        var id = deal.GetProperty("id").GetString();
        Assert.Equal(400, (await SendAsync(provider, "POST", $"{company}/opportunities({id})/DotFoundry.markLost", new { reason = "x" })).Status);
        var future = await SendAsync(provider, "POST", $"{company}/opportunities({id})/DotFoundry.markLost", new { closedOn = "2999-01-01" });
        Assert.Equal(400, future.Status);
        Assert.Equal("closedOn", future.Json.GetProperty("error").GetProperty("target").GetString());
        Assert.Equal(204, (await SendAsync(provider, "POST", $"{company}/opportunities({id})/DotFoundry.markLost", new { closedOn = "2026-10-01" })).Status);
        var after = await SendAsync(provider, "GET", $"{company}/opportunities({id})");
        Assert.Equal("Lost", after.Json.GetProperty("stage").GetString());
        Assert.True(after.Json.GetProperty("closed").GetBoolean());
        // Without parameters, the defaults apply; an action without options accepts no properties.
        var other = (await SendAsync(provider, "POST", $"{company}/opportunities", new { title = "Other deal", accountNumber = "FB-3000", amount = 1000 })).Json.GetProperty("id").GetString();
        Assert.Equal(204, (await SendAsync(provider, "POST", $"{company}/opportunities({other})/DotFoundry.markLost")).Status);
        Assert.Equal(400, (await SendAsync(provider, "POST", $"{company}/opportunities({other})/DotFoundry.markWon", new { force = true })).Status);
    }

    [Fact]
    public async Task Without_permission_to_run_the_page_or_read_the_table_the_api_answers_403()
    {
        pg.SkipIfUnavailable();
        var (provider, company) = await StartAsync(services => services.AddScoped<IPermissions>(_ => new OnlyPermissions(typeof(ContactApi))));
        await using var _ = provider;

        var accounts = await SendAsync(provider, "GET", $"{company}/accounts");
        Assert.Equal(403, accounts.Status);
        Assert.Equal("Forbidden", accounts.Json.GetProperty("error").GetProperty("code").GetString());
        // Can run the contacts page but cannot read the table: also 403.
        Assert.Equal(403, (await SendAsync(provider, "GET", $"{company}/contacts")).Status);
    }

    [Fact]
    public async Task A_client_limited_to_other_environments_gets_403_here()
    {
        pg.SkipIfUnavailable();
        var (provider, company) = await StartAsync();
        await using var _ = provider;

        static System.Security.Claims.ClaimsPrincipal Client(params string[] environments)
            => new(new System.Security.Claims.ClaimsIdentity(environments.Select(e => new System.Security.Claims.Claim(ApiService.EnvironmentClaim, e)), "Bearer"));
        var denied = await SendAsync(provider, "GET", $"{company}/accounts", user: Client("default/sandbox"));
        Assert.Equal(403, denied.Status);
        Assert.Equal(200, (await SendAsync(provider, "GET", $"{company}/accounts", user: Client("default/sandbox", "default/production"))).Status);
    }

    [Fact]
    public async Task An_api_client_gets_a_signed_short_link_to_an_embedded_page()
    {
        pg.SkipIfUnavailable();
        var clients = new EmbedClients();
        var (provider, company) = await StartAsync(services =>
        {
            services.AddDataProtection();
            services.AddHttpContextAccessor();
            services.AddScoped<DotFoundry.UI.Services.EmbedLinks>();
            services.AddScoped<DotFoundry.Pages.IEmbedLinks>(p => p.GetRequiredService<DotFoundry.UI.Services.EmbedLinks>());
            services.AddScoped<DotFoundry.Extensions.ICurrentUser, ApiClient>();
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<DotFoundry.UI.Services.EmbedRedemptions>();
            services.AddSingleton<DotFoundry.UI.Services.IEmbedClientCheck>(clients);
        });
        await using var _ = provider;

        var account = (await SendAsync(provider, "GET", $"{company}/accounts?$filter=number eq 'NW-1010'")).Json.GetProperty("value")[0];
        var id = account.GetProperty("id").GetString();
        var link = await SendAsync(provider, "POST", $"{company}/accounts({id})/DotFoundry.embedLink");
        Assert.Equal(200, link.Status);
        var url = link.Json.GetProperty("value").GetString()!;
        Assert.StartsWith("/default/production/embed/account-card?t=", url);
        var token = Uri.UnescapeDataString(url[(url.IndexOf("?t=", StringComparison.Ordinal) + 3)..]);

        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<EnvironmentAccessor>();
        session.Use(provider.GetRequiredService<EnvironmentRegistry>().Default, "Main");
        var links = scope.ServiceProvider.GetRequiredService<DotFoundry.UI.Services.EmbedLinks>();
        var ticket = links.Read(token);
        Assert.NotNull(ticket);
        Assert.Equal(typeof(AccountCard).FullName, ticket.Page);
        Assert.Equal(Guid.Parse(id!), ticket.Record);
        Assert.Equal("Main", ticket.Company);
        Assert.Equal("erp-connector", ticket.ClientId);
        Assert.Equal(["CRM-READ"], ticket.Roles);
        Assert.Equal(("client-app", "stamp-1"), (ticket.Application, ticket.Stamp));
        // Changed or without a token: rejected.
        Assert.Null(links.Read(token[..^4] + "AAAA"));
        Assert.Null(links.Read(null));

        // A link opens once, and only while its API client is unchanged.
        Assert.NotNull(await links.RedeemAsync(token));
        Assert.Null(await links.RedeemAsync(token));
        var other = Uri.UnescapeDataString((await SendAsync(provider, "POST", $"{company}/accounts({id})/DotFoundry.embedLink")).Json.GetProperty("value").GetString()!.Split("?t=")[1]);
        clients.Active = false;
        Assert.Null(await links.RedeemAsync(other));
        Assert.False(await links.IsActiveAsync(ticket));

        // The embedded diagram carries filters, not a record.
        var hierarchy = await SendAsync(provider, "POST", $"{company}/accounts({id})/DotFoundry.hierarchyLink");
        var filtered = links.Read(Uri.UnescapeDataString(hierarchy.Json.GetProperty("value").GetString()!.Split("?t=")[1]));
        Assert.Null(filtered!.Record);
        Assert.Equal("No", filtered.Filters.Single().Key);

        // Only an API client requests links, short-lived and only to embeddable pages.
        Assert.Throws<DotFoundry.Tables.PlatformException>(() => new DotFoundry.UI.Services.EmbedLinks(scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(), session, new DotFoundry.Runtime.DevelopmentUser(),
            scope.ServiceProvider.GetRequiredService<IMetadataModelProvider>(), new HttpContextAccessor()).Create<AccountCard>(new Account()));
        Assert.Throws<DotFoundry.Tables.PlatformException>(() => links.Create<AccountCard>(new Account(), TimeSpan.FromHours(2)));
        Assert.Throws<DotFoundry.Tables.PlatformException>(() => links.Create<AccountList>(new Account()));
    }

    /// <summary>Whether the API client of embedded links is still unchanged, as the test says.</summary>
    private sealed class EmbedClients : DotFoundry.UI.Services.IEmbedClientCheck
    {
        public bool Active { get; set; } = true;

        public Task<bool> IsActiveAsync(DotFoundry.UI.Services.EmbedTicket ticket, CancellationToken cancellationToken = default)
            => Task.FromResult(Active && ticket.Stamp == "stamp-1");
    }

    /// <summary>An API client, as its token leaves it.</summary>
    private sealed class ApiClient : DotFoundry.Extensions.ICurrentUser
    {
        public Guid UserId => Guid.Empty;
        public string DisplayName => "ERP connector";
        public System.Security.Claims.ClaimsPrincipal Principal { get; } = new(new System.Security.Claims.ClaimsIdentity(
            [new(SecurityDefaults.ClientIdClaim, "erp-connector"), new(System.Security.Claims.ClaimTypes.Role, "CRM-READ"), new("sub", "client-app"),
             new(DotFoundry.Security.Services.ActiveApiClients.StampClaim, "stamp-1")], "Bearer"));
        public IReadOnlyCollection<string> Roles => ["CRM-READ"];
        public string? UserCode => null;
    }

    /// <summary>Can only run the given pages and has no table permissions.</summary>
    private sealed class OnlyPermissions(params Type[] pages) : IPermissions
    {
        public bool Can(Type entityType, TablePermission permission) => false;
        public bool CanRun(Type pageType) => pages.Contains(pageType);
        public bool IsSuper => false;
        public void Require(Type entityType, TablePermission permission) => throw new PermissionDeniedException($"No {permission} on {entityType.Name}.");
        public void RequireRun(Type pageType)
        {
            if (!CanRun(pageType)) throw new PermissionDeniedException($"No access to {pageType.Name}.");
        }
    }
}
