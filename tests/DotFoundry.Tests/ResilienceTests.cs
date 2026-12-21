using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Api;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Which database failures count as transient.</summary>
public class TransientErrorsTests
{
    private static PostgresException Postgres(string state) => new("test", "ERROR", "ERROR", state);

    [Theory]
    [InlineData(PostgresErrorCodes.LockNotAvailable)]
    [InlineData(PostgresErrorCodes.DeadlockDetected)]
    [InlineData(PostgresErrorCodes.SerializationFailure)]
    [InlineData(PostgresErrorCodes.QueryCanceled)]
    public void Lock_deadlock_serialization_and_timeout_are_transient(string state)
    {
        Assert.True(TransientErrors.IsTransient(Postgres(state)));
        Assert.True(TransientErrors.IsTransient(new DbUpdateException("wrapped", Postgres(state))));
    }

    [Fact]
    public void Constraint_errors_and_stale_versions_are_not_transient()
    {
        Assert.False(TransientErrors.IsTransient(Postgres(PostgresErrorCodes.UniqueViolation)));
        Assert.False(TransientErrors.IsTransient(new DbUpdateConcurrencyException("changed")));
        Assert.False(TransientErrors.IsTransient(new InvalidOperationException("other")));
    }

    [Fact]
    public void A_translated_lock_error_is_a_transient_DF0530()
    {
        var translated = UserErrors.Translate(new DbUpdateException("save", Postgres(PostgresErrorCodes.DeadlockDetected)),
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, "test");
        var transient = Assert.IsType<TransientDataException>(translated);
        Assert.Contains(ResilienceErrors.Transient, transient.Message);
        Assert.True(TransientErrors.IsTransient(transient));
    }
}

/// <summary>
/// Transactional resilience: API validation in the save's transaction, transient failures as 503 and retried jobs,
/// idempotent POST requests, and deletes of a row someone changed after it was read.
/// </summary>
public class ResilienceTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly Assembly Package = DynamicAssembly.Compile("t.res", """
        namespace TRes;
        using System.Linq;
        using System.Threading;
        using System.Threading.Tasks;
        using DotFoundry.Jobs;

        public static class Recorder
        {
            public static int Attempts;
            public static bool Done;
        }

        [Table("res_item")]
        public class ResItem : TableEntity, IValidations<ResItem>
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [MaxLength(50), Field("description")] public string Description { get; set; } = "";
            [Field("qty")] public int Qty { get; set; }

            public static void Validations(ValidationBuilder<ResItem> v)
                => v.OnChange(x => x.Description, (x, data, _) =>
                {
                    data.Add(new ResLog { Text = x.Description });
                    return Task.CompletedTask;
                });
        }

        [Table("res_log")]
        public class ResLog : TableEntity
        {
            [Key, AutoIncrement, Field("entry_no")] public int EntryNo { get; set; }
            [MaxLength(50), Field("text")] public string Text { get; set; } = "";
        }

        [Page, DotFoundry.Pages.ApiPage(Publisher = "acme", Group = "res", EntityName = "item", EntitySetName = "items")]
        public class ResItemApi : DotFoundry.Pages.ApiPage<ResItem>
        {
            protected override void Build(DotFoundry.Pages.ApiBuilder<ResItem> api)
            {
                api.Field(i => i.No);
                api.Field(i => i.Description);
                api.Field(i => i.Qty);
            }

            [DotFoundry.Pages.PageAction("Grab"), DotFoundry.Pages.ServiceEnabled]
            public void Grab(ResItem item, IDataContext data) => data.Query<ResLog>().ForUpdate(LockWait.NoWait).ToList();
        }

        [Job("grab")]
        public sealed class GrabJob : IJob
        {
            public Task RunAsync(JobContext context)
            {
                try { context.Data.Query<ResLog>().ForUpdate(LockWait.NoWait).ToList(); }
                finally { Interlocked.Increment(ref Recorder.Attempts); }
                Recorder.Done = true;
                return Task.CompletedTask;
            }
        }
        """, "TRes");

    private const string Route = "acme/res/v1.0";

    private sealed record Response(int Status, string Text, IHeaderDictionary Headers)
    {
        public JsonElement Json => JsonDocument.Parse(Text).RootElement;
    }

    private static async Task<Response> SendAsync(ServiceProvider provider, string method, string path, object? body = null, string? ifMatch = null, string? idempotencyKey = null)
    {
        await using var scope = provider.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Method = method;
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("erp.test");
        http.Request.Path = $"/default/production/api/{Route}/{path}";
        if (body is not null)
        {
            http.Request.ContentType = "application/json";
            http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body as string ?? JsonSerializer.Serialize(body)));
        }
        if (ifMatch is not null) http.Request.Headers.IfMatch = ifMatch;
        if (idempotencyKey is not null) http.Request.Headers[ApiIdempotency.Header] = idempotencyKey;
        var output = new MemoryStream();
        http.Response.Body = output;
        await scope.ServiceProvider.GetRequiredService<ApiService>().HandleAsync(http, "default", "production", "acme", "res", "v1.0", path);
        return new Response(http.Response.StatusCode, Encoding.UTF8.GetString(output.ToArray()), http.Response.Headers);
    }

    private async Task<(ServiceProvider Provider, EnvironmentRuntime Production, string Company)> StartAsync()
    {
        var provider = PlatformServices.Build(pg, TimeProvider.System, Package);
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Environments.Single(e => e.Name == "production");
        var companies = await SendAsync(provider, "GET", "companies");
        var main = companies.Json.GetProperty("value").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "Main");
        // Each test starts from empty tables (the fixture's database is shared by the class).
        await using (var session = PlatformServices.Session(provider, production, null))
        await using (var db = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync())
            await db.Database.ExecuteSqlRawAsync("delete from t_res.res_item; delete from t_res.res_log; delete from dotfoundry.api_idempotency_key");
        return (provider, production, $"companies({main.GetProperty("id").GetString()})");
    }

    /// <summary>Holds a lock on every log row in another connection until disposed.</summary>
    private static async Task<IAsyncDisposable> LockLogAsync(ServiceProvider provider, EnvironmentRuntime production)
    {
        var session = PlatformServices.Session(provider, production, "Main");
        if (await LogCountAsync(provider, production, "lock") == 0)
        {
            var logs = production.Models.Current.FindTable(Package.GetType("TRes.ResLog")!)!;
            var row = EntityTools.New(logs);
            logs.Field("Text").SetValue(row, "lock");
            await session.ServiceProvider.GetRequiredService<TableService>().SaveAsync(logs, row, null);
        }
        var db = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
        var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("select 1 from t_res.res_log for update");
        return new Lock(async () =>
        {
            await transaction.RollbackAsync();
            await transaction.DisposeAsync();
            await db.DisposeAsync();
            await session.DisposeAsync();
        });
    }

    private sealed class Lock(Func<Task> release) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await release();
    }

    private static async Task<int> LogCountAsync(ServiceProvider provider, EnvironmentRuntime production, string text)
    {
        await using var session = PlatformServices.Session(provider, production, null);
        await using var db = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
        return await db.Database.SqlQueryRaw<int>("select count(*)::int as \"Value\" from t_res.res_log where text = {0}", text).SingleAsync();
    }

    [Fact]
    public async Task What_field_validation_writes_is_rolled_back_with_a_failed_patch()
    {
        pg.SkipIfUnavailable();
        var (provider, production, company) = await StartAsync();
        await using var _ = provider;
        var created = await SendAsync(provider, "POST", $"{company}/items", new { no = "A" });
        Assert.Equal(201, created.Status);
        var id = created.Json.GetProperty("id").GetString();

        // Description is validated (its change reaction writes a log row), then qty fails: nothing is kept.
        var failed = await SendAsync(provider, "PATCH", $"{company}/items({id})", new { description = "Rolled back", qty = "many" }, "*");
        Assert.Equal(400, failed.Status);
        Assert.Equal(0, await LogCountAsync(provider, production, "Rolled back"));

        var saved = await SendAsync(provider, "PATCH", $"{company}/items({id})", new { description = "Kept", qty = 3 }, "*");
        Assert.Equal(200, saved.Status);
        Assert.Equal(1, await LogCountAsync(provider, production, "Kept"));
    }

    [Fact]
    public async Task A_locked_row_answers_503_with_retry_after()
    {
        pg.SkipIfUnavailable();
        var (provider, production, company) = await StartAsync();
        await using var _ = provider;
        var id = (await SendAsync(provider, "POST", $"{company}/items", new { no = "L" })).Json.GetProperty("id").GetString();
        await using (await LockLogAsync(provider, production))
        {
            var busy = await SendAsync(provider, "POST", $"{company}/items({id})/DotFoundry.grab");
            Assert.Equal(503, busy.Status);
            Assert.Equal(ApiService.RetryAfterSeconds.ToString(), busy.Headers.RetryAfter.ToString());
            Assert.Contains(ResilienceErrors.Transient, busy.Json.GetProperty("error").GetProperty("message").GetString());
        }
        Assert.Equal(204, (await SendAsync(provider, "POST", $"{company}/items({id})/DotFoundry.grab")).Status);
    }

    [Fact]
    public async Task A_job_that_hits_a_lock_runs_again_without_using_an_attempt()
    {
        pg.SkipIfUnavailable();
        var (provider, production, _) = await StartAsync();
        await using var __ = provider;
        var recorder = Package.GetType("TRes.Recorder")!;
        recorder.GetField("Attempts")!.SetValue(null, 0);
        recorder.GetField("Done")!.SetValue(null, false);
        var held = await LockLogAsync(provider, production);
        await using var session = PlatformServices.Session(provider, production, "Main");
        var run = session.ServiceProvider.GetRequiredService<ExtensionJobRunner>().RunAsync(production.Name, "t.res:grab", "Main", null, CancellationToken.None);
        // The first run fails on the lock; the retry waits a second, and by then the lock is gone.
        while ((int)recorder.GetField("Attempts")!.GetValue(null)! < 1) await Task.Delay(20);
        await held.DisposeAsync();
        await run;
        Assert.Equal(2, (int)recorder.GetField("Attempts")!.GetValue(null)!);
        Assert.True((bool)recorder.GetField("Done")!.GetValue(null)!);
    }

    [Fact]
    public async Task An_idempotent_post_runs_once_and_replays_its_response()
    {
        pg.SkipIfUnavailable();
        var (provider, _, company) = await StartAsync();
        await using var __ = provider;
        var first = await SendAsync(provider, "POST", $"{company}/items", new { no = "I-1", description = "Once" }, idempotencyKey: "order-1");
        Assert.Equal(201, first.Status);
        Assert.False(first.Headers.ContainsKey(ApiIdempotency.ReplayedHeader));

        var again = await SendAsync(provider, "POST", $"{company}/items", new { no = "I-1", description = "Once" }, idempotencyKey: "order-1");
        Assert.Equal(201, again.Status);
        Assert.Equal("true", again.Headers[ApiIdempotency.ReplayedHeader].ToString());
        Assert.Equal(first.Text, again.Text);
        Assert.Equal(first.Headers.Location.ToString(), again.Headers.Location.ToString());
        var list = await SendAsync(provider, "GET", $"{company}/items");
        Assert.Single(list.Json.GetProperty("value").EnumerateArray(), i => i.GetProperty("no").GetString() == "I-1");

        // The same key with another body: 422.
        var other = await SendAsync(provider, "POST", $"{company}/items", new { no = "I-2" }, idempotencyKey: "order-1");
        Assert.Equal(422, other.Status);
        Assert.Contains(ResilienceErrors.IdempotencyMismatch, other.Text);

        // A key that is not printable ASCII: 400.
        var invalid = await SendAsync(provider, "POST", $"{company}/items", new { no = "I-3" }, idempotencyKey: "pedido-ñ");
        Assert.Equal(400, invalid.Status);
        Assert.Contains(ResilienceErrors.IdempotencyInvalid, invalid.Text);

        // A failed request releases its key: sending it again runs it again.
        var duplicate = await SendAsync(provider, "POST", $"{company}/items", new { no = "I-1" }, idempotencyKey: "order-2");
        Assert.Equal(400, duplicate.Status);
        var retried = await SendAsync(provider, "POST", $"{company}/items", new { no = "I-1" }, idempotencyKey: "order-2");
        Assert.Equal(400, retried.Status);
        Assert.False(retried.Headers.ContainsKey(ApiIdempotency.ReplayedHeader));
    }

    [Fact]
    public async Task A_key_whose_request_is_still_running_answers_409()
    {
        pg.SkipIfUnavailable();
        var (provider, production, company) = await StartAsync();
        await using var _ = provider;
        var body = JsonSerializer.Serialize(new { no = "R-1" });
        // The first request claimed the key and has not finished (or stopped before keeping its response).
        await using (var session = PlatformServices.Session(provider, production, null))
        await using (var db = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync())
        {
            var path = $"/default/production/api/{Route}/{company}/items";
            using var sha = System.Security.Cryptography.SHA256.Create();
            var hash = Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes($"POST {path}\n{body}"))).ToLowerInvariant();
            db.Add(new ApiIdempotencyKey { ClientId = "", IdempotencyKey = "running", RequestHash = hash, CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) });
            await db.SaveChangesAsync();
        }
        var second = await SendAsync(provider, "POST", $"{company}/items", body, idempotencyKey: "running");
        Assert.Equal(409, second.Status);
        var list = await SendAsync(provider, "GET", $"{company}/items");
        Assert.DoesNotContain(list.Json.GetProperty("value").EnumerateArray(), i => i.GetProperty("no").GetString() == "R-1");
    }

    [Fact]
    public async Task Deleting_a_row_changed_after_it_was_read_is_DF0382()
    {
        pg.SkipIfUnavailable();
        var (provider, production, company) = await StartAsync();
        await using var _ = provider;
        await SendAsync(provider, "POST", $"{company}/items", new { no = "D-1" });
        await SendAsync(provider, "POST", $"{company}/items", new { no = "D-2" });
        await using var session = PlatformServices.Session(provider, production, "Main");
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var table = production.Models.Current.FindTable(Package.GetType("TRes.ResItem")!)!;
        var read = (await tables.ListAsync(table, new ListQuery())).Items;
        var card = (await tables.FindAsync(table, read.Single(r => table.Field("No").GetValue(r) as string == "D-1").SystemId))!;

        // Someone else changes both rows after they were read.
        foreach (var row in read)
        {
            var current = (await tables.FindAsync(table, row.SystemId))!;
            table.Field("Description").SetValue(current.Entity, "Changed");
            await tables.SaveAsync(table, current.Entity, current.Version);
        }

        var fromCard = await Assert.ThrowsAsync<ConcurrentChangeException>(() => tables.DeleteAsync(table, card.Entity.SystemId, card.Version));
        Assert.Contains(HardeningErrors.ConcurrentChange, fromCard.Message);
        var fromList = await Assert.ThrowsAsync<ConcurrentChangeException>(() => tables.DeleteAsync(table, read));
        Assert.Contains(HardeningErrors.ConcurrentChange, fromList.Message);
        Assert.Equal(2, (await tables.ListAsync(table, new ListQuery())).Items.Count);

        // Read again, they are deleted.
        var fresh = (await tables.ListAsync(table, new ListQuery())).Items;
        Assert.Equal(2, await tables.DeleteAsync(table, fresh));
    }
}
