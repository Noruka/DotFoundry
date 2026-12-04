using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Tests.Support;
using static DotFoundry.Tests.Support.ApiClient;

namespace DotFoundry.Tests;

/// <summary>
/// JSON <c>$batch</c> over the <c>Northwind.Crm</c> API pages: ordering, atomic groups, references and limits.
/// </summary>
public class ApiBatchTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private async Task<(ServiceProvider Provider, string Company)> StartAsync()
    {
        var provider = PlatformServices.Build(pg, TimeProvider.System, null, SampleExtensionsCompilerTests.Assemblies);
        await PlatformServices.StartAsync(provider);
        return (provider, await MainCompanyAsync(provider));
    }

    private static Task<ApiResponse> BatchAsync(ServiceProvider provider, object[] requests, Dictionary<string, string>? headers = null)
        => SendAsync(provider, "POST", "$batch", new { requests }, headers: headers);

    private static Dictionary<string, JsonElement> ById(ApiResponse response)
    {
        Assert.Equal(200, response.Status);
        return response.Json.GetProperty("responses").EnumerateArray().ToDictionary(r => r.GetProperty("id").GetString()!);
    }

    private static int Status(JsonElement response) => response.GetProperty("status").GetInt32();

    [Fact]
    public async Task A_batch_runs_its_requests_in_order_with_references_and_its_own_errors()
    {
        pg.SkipIfUnavailable();
        var (provider, company) = await StartAsync();
        await using var _ = provider;

        var responses = ById(await BatchAsync(provider,
        [
            new { id = "1", method = "POST", url = $"{company}/accounts", body = new { displayName = "Batch Bikes", type = "Prospect" } },
            new { id = "2", method = "POST", url = "$1/contacts", dependsOn = new[] { "1" }, body = new { displayName = "Eva Batch" } },
            new { id = "3", method = "GET", url = $"{company}/accounts?$filter=displayName eq 'Batch Bikes'&$expand=contacts" },
            new { id = "4", method = "PATCH", url = "$1", headers = new Dictionary<string, string> { ["If-Match"] = "W/\"1\"" }, body = new { city = "Lyon" } },
            new { id = "5", method = "PATCH", url = "$1", headers = new Dictionary<string, string> { ["If-Match"] = "*" }, body = new { city = "Nantes" } },
            new { id = "6", method = "GET", url = $"/default/production/api/{Route}/{company}/accounts?$filter=city eq 'Nantes'&$select=displayName" },
        ]));

        Assert.Equal(201, Status(responses["1"]));
        Assert.Contains("/accounts(", responses["1"].GetProperty("headers").GetProperty("location").GetString());
        Assert.Equal(201, Status(responses["2"]));
        Assert.Equal(responses["1"].GetProperty("body").GetProperty("number").GetString(), responses["2"].GetProperty("body").GetProperty("accountNumber").GetString());
        var listed = responses["3"].GetProperty("body").GetProperty("value")[0];
        Assert.Equal("Eva Batch", listed.GetProperty("contacts")[0].GetProperty("displayName").GetString());
        // A stale etag fails on its own; the batch continues.
        Assert.Equal(412, Status(responses["4"]));
        Assert.Equal("PreconditionFailed", responses["4"].GetProperty("body").GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(200, Status(responses["5"]));
        Assert.Equal("Batch Bikes", responses["6"].GetProperty("body").GetProperty("value")[0].GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task A_failing_request_rolls_back_its_atomicity_group_and_its_dependants_are_not_run()
    {
        pg.SkipIfUnavailable();
        var (provider, company) = await StartAsync();
        await using var _ = provider;
        var accounts = $"{company}/accounts";
        var before = await CountAsync(provider, accounts);
        var contact = (await SendAsync(provider, "GET", $"{company}/contacts?$top=1")).Json.GetProperty("value")[0];
        var opportunity = (await SendAsync(provider, "GET", $"{company}/opportunities?$filter=closed eq false&$top=1")).Json.GetProperty("value")[0];

        var responses = ById(await BatchAsync(provider,
        [
            new { id = "a", method = "POST", url = accounts, atomicityGroup = "g1", body = new { displayName = "Rolled Back Ltd", type = "Customer" } },
            new { id = "b", method = "POST", url = "$a/contacts", atomicityGroup = "g1", body = new { displayName = "Ghost" } },
            new { id = "c", method = "DELETE", url = $"{company}/contacts({contact.GetProperty("id").GetString()})", atomicityGroup = "g1", headers = new Dictionary<string, string> { ["If-Match"] = "*" } },
            new { id = "d", method = "POST", url = $"{company}/opportunities({opportunity.GetProperty("id").GetString()})/DotFoundry.markWon", atomicityGroup = "g1" },
            new { id = "e", method = "PATCH", url = "$a", atomicityGroup = "g1", headers = new Dictionary<string, string> { ["If-Match"] = "*" }, body = new { openPipeline = 1 } },
            new { id = "f", method = "GET", url = $"{accounts}?$top=1", dependsOn = new[] { "g1" } },
            new { id = "g", method = "GET", url = $"{accounts}?$top=1" },
        ]));

        // e writes a computed property: it fails, and the whole group with it.
        foreach (var id in new[] { "a", "b", "c", "d", "e" })
        {
            Assert.Equal(400, Status(responses[id]));
            Assert.Equal("openPipeline", responses[id].GetProperty("body").GetProperty("error").GetProperty("target").GetString());
        }
        Assert.Equal(424, Status(responses["f"]));
        Assert.Equal(200, Status(responses["g"]));

        Assert.Equal(before, await CountAsync(provider, accounts));
        Assert.Equal(200, (await SendAsync(provider, "GET", $"{company}/contacts({contact.GetProperty("id").GetString()})")).Status);
        var reread = await SendAsync(provider, "GET", $"{company}/opportunities({opportunity.GetProperty("id").GetString()})");
        Assert.False(reread.Json.GetProperty("closed").GetBoolean());
    }

    [Fact]
    public async Task A_successful_group_commits_everything_including_actions()
    {
        pg.SkipIfUnavailable();
        var (provider, company) = await StartAsync();
        await using var _ = provider;
        var opportunity = (await SendAsync(provider, "GET", $"{company}/opportunities?$filter=closed eq false&$top=1")).Json.GetProperty("value")[0];
        var id = opportunity.GetProperty("id").GetString();

        var responses = ById(await BatchAsync(provider,
        [
            new { id = "1", method = "POST", url = $"{company}/accounts", atomicityGroup = "g", body = new { displayName = "Committed Corp", type = "Customer" } },
            new { id = "2", method = "POST", url = $"{company}/opportunities({id})/DotFoundry.markLost", atomicityGroup = "g", body = new { closedOn = "2026-10-01" } },
        ]));
        Assert.Equal(201, Status(responses["1"]));
        Assert.Equal(204, Status(responses["2"]));
        Assert.Equal(1, await CountAsync(provider, $"{company}/accounts", "displayName eq 'Committed Corp'"));
        Assert.True((await SendAsync(provider, "GET", $"{company}/opportunities({id})")).Json.GetProperty("closed").GetBoolean());
    }

    [Fact]
    public async Task Isolation_snapshot_makes_the_whole_batch_one_transaction()
    {
        pg.SkipIfUnavailable();
        var (provider, company) = await StartAsync();
        await using var _ = provider;
        var accounts = $"{company}/accounts";

        var responses = ById(await BatchAsync(provider,
        [
            new { id = "1", method = "POST", url = accounts, body = new { displayName = "Snapshot One", type = "Customer" } },
            new { id = "2", method = "POST", url = accounts, body = new { displayName = "Snapshot Two", type = "Friend" } },
        ], new Dictionary<string, string> { ["Isolation"] = "snapshot" }));
        Assert.Equal(400, Status(responses["1"]));
        Assert.Equal(400, Status(responses["2"]));
        Assert.Equal(0, await CountAsync(provider, accounts, "startswith(displayName,'Snapshot')"));
    }

    [Fact]
    public async Task Prefer_continue_on_error_false_stops_at_the_first_failure()
    {
        pg.SkipIfUnavailable();
        var (provider, company) = await StartAsync();
        await using var _ = provider;

        var response = await BatchAsync(provider,
        [
            new { id = "1", method = "GET", url = $"{company}/nothing" },
            new { id = "2", method = "GET", url = $"{company}/accounts?$top=1" },
        ], new Dictionary<string, string> { ["Prefer"] = "odata.continue-on-error=false" });
        var responses = ById(response);
        Assert.Equal(404, Status(responses["1"]));
        Assert.False(responses.ContainsKey("2"));
    }

    [Fact]
    public async Task Batches_are_limited_and_cannot_leave_their_environment()
    {
        pg.SkipIfUnavailable();
        var (provider, company) = await StartAsync();
        await using var _ = provider;

        var tooMany = await BatchAsync(provider, [.. Enumerable.Range(1, 101).Select(i => (object)new { id = $"{i}", method = "GET", url = "companies" })]);
        Assert.Equal(400, tooMany.Status);
        Assert.Equal("BatchTooLarge", tooMany.Json.GetProperty("error").GetProperty("code").GetString());

        var responses = ById(await BatchAsync(provider,
        [
            new { id = "1", method = "GET", url = $"/default/sandbox/api/{Route}/companies" },
            new { id = "2", method = "GET", url = "https://elsewhere.test/default/production/api/northwind/crm/v1.0/companies" },
            new { id = "3", method = "POST", url = "$batch", body = new { requests = Array.Empty<object>() } },
            new { id = "4", method = "GET", url = "$9/contacts" },
            new { id = "5", method = "GET", url = $"https://erp.test/default/production/api/{Route}/{company}/accounts?$top=1" },
        ]));
        Assert.Equal(400, Status(responses["1"]));
        Assert.Equal(400, Status(responses["2"]));
        Assert.Equal(400, Status(responses["3"]));
        Assert.Equal(400, Status(responses["4"]));
        Assert.Equal(200, Status(responses["5"]));

        Assert.Equal(405, (await SendAsync(provider, "GET", "$batch")).Status);
        Assert.Equal(415, (await SendAsync(provider, "POST", "$batch", "--batch_1--", contentType: "multipart/mixed; boundary=batch_1")).Status);
        var duplicated = await BatchAsync(provider, [new { id = "1", method = "GET", url = "companies" }, new { id = "1", method = "GET", url = "companies" }]);
        Assert.Equal(400, duplicated.Status);
        var split = await BatchAsync(provider,
        [
            new { id = "1", method = "GET", url = "companies", atomicityGroup = "g" },
            new { id = "2", method = "GET", url = "companies" },
            new { id = "3", method = "GET", url = "companies", atomicityGroup = "g" },
        ]);
        Assert.Equal(400, split.Status);
    }
}
