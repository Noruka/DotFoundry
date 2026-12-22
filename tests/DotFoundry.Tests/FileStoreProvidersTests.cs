using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Http;
using DotFoundry.Runtime.Storage;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// File stores added by extensions (<c>FileStoreHandler</c>): detection, settings, choosing one for an environment, the
/// migration that moves the files there, and the private network allow-list their outbound calls go through.
/// </summary>
public class FileStoreProvidersTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string Store = """
        [Table("doc")] public class Doc : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
        }

        public sealed class MemorySettings
        {
            [Required, Caption("Bucket")] public string Bucket { get; set; } = "";
            [DotFoundry.Tables.Secret, Caption("Access token")] public string? Token { get; set; }
            public int Attempts { get; set; }
        }

        // Keeps the objects in memory, per bucket; it refuses to work without the right token.
        [Caption("Memory store")]
        public sealed class MemoryStore : DotFoundry.Files.FileStoreHandler<MemorySettings>
        {
            public static readonly System.Collections.Generic.Dictionary<string, byte[]> Objects = new();

            private string Name(string key)
            {
                if (Settings.Token != "s3cret") throw new System.InvalidOperationException("Wrong token.");
                return Settings.Bucket + ":" + key;
            }

            public override async System.Threading.Tasks.Task PutAsync(string key, System.IO.Stream content, long length, string contentType, System.Threading.CancellationToken cancellationToken)
            {
                var buffer = new System.IO.MemoryStream();
                await content.CopyToAsync(buffer, cancellationToken);
                lock (Objects) Objects[Name(key)] = buffer.ToArray();
            }

            public override System.Threading.Tasks.Task<System.IO.Stream?> OpenReadAsync(string key, System.Threading.CancellationToken cancellationToken)
            {
                lock (Objects)
                    return System.Threading.Tasks.Task.FromResult<System.IO.Stream?>(Objects.TryGetValue(Name(key), out var bytes) ? new System.IO.MemoryStream(bytes) : null);
            }

            public override System.Threading.Tasks.Task DeleteAsync(string key, System.Threading.CancellationToken cancellationToken)
            {
                lock (Objects) Objects.Remove(Name(key));
                return System.Threading.Tasks.Task.CompletedTask;
            }

            public override System.Collections.Generic.IAsyncEnumerable<DotFoundry.Files.FileStoreItem> ListAsync(string prefix, System.Threading.CancellationToken cancellationToken)
            {
                var start = Name("");
                lock (Objects)
                    return DotFoundry.Files.FileStoreItems.From(System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(
                        System.Linq.Enumerable.Where(Objects, o => o.Key.StartsWith(start + prefix)),
                        o => new DotFoundry.Files.FileStoreItem(o.Key.Substring(start.Length), o.Value.Length, System.DateTimeOffset.UtcNow))));
            }
        }
        """;

    [Fact]
    public void Handlers_are_detected_with_their_settings_and_invalid_settings_are_DF0515()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.stores", Store));
        var store = Assert.Single(model.FileStores);
        Assert.Equal("Memory store", store.SourceCaption);
        Assert.Equal(store.ClrType.FullName, store.Code);
        Assert.Equal(["Bucket", "Token", "Attempts"], store.Settings.Select(s => s.Property.Name));
        Assert.Equal(["Bucket", "Access token", "Attempts"], store.Settings.Select(s => s.SourceCaption));
        Assert.True(store.Settings[0].Required);
        Assert.True(store.Settings[1].Secret);
        Assert.Equal(FileStoreSettingType.Integer, store.Settings[2].Type);

        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.stores.bad", """
            public sealed class BadSettings { public System.DateTime When { get; set; } }
            public sealed class BadStore : DotFoundry.Files.FileStoreHandler<BadSettings>
            {
                public override System.Threading.Tasks.Task PutAsync(string key, System.IO.Stream content, long length, string contentType, System.Threading.CancellationToken cancellationToken) => System.Threading.Tasks.Task.CompletedTask;
                public override System.Threading.Tasks.Task<System.IO.Stream?> OpenReadAsync(string key, System.Threading.CancellationToken cancellationToken) => System.Threading.Tasks.Task.FromResult<System.IO.Stream?>(null);
                public override System.Threading.Tasks.Task DeleteAsync(string key, System.Threading.CancellationToken cancellationToken) => System.Threading.Tasks.Task.CompletedTask;
                public override System.Collections.Generic.IAsyncEnumerable<DotFoundry.Files.FileStoreItem> ListAsync(string prefix, System.Threading.CancellationToken cancellationToken) => DotFoundry.Files.FileStoreItems.From(new DotFoundry.Files.FileStoreItem[0]);
            }
            """)));
        Assert.Equal(MetadataErrorCodes.InvalidFileStore, Assert.Single(error.Errors).Code);
    }

    [Fact]
    public async Task An_environment_moves_its_files_to_an_extension_store_with_a_verified_migration()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var assembly = DynamicAssembly.Compile("t.stores.flow", Store);
        await using var provider = PlatformServices.Build(pg, clock, assembly);
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Default;
        var stores = provider.GetRequiredService<FileStores>();
        var migrations = provider.GetRequiredService<FileMigrations>();
        var runner = provider.GetRequiredService<FileMigrationRunner>();
        runner.RetryDelays = [];
        var objects = (Dictionary<string, byte[]>)assembly.GetType("MemoryStore")!.GetField("Objects")!.GetValue(null)!;
        var code = production.Services.Model.FileStores.Single().Code;

        // Two files in the platform's store.
        DotFoundry.Files.StoredFileInfo first, second;
        await using (var session = PlatformServices.Session(provider, production, "Main"))
        {
            var files = session.ServiceProvider.GetRequiredService<FileStorage>();
            first = await files.SaveAsync("a.txt", "text/plain", new MemoryStream("first"u8.ToArray()), null, null);
            second = await files.SaveAsync("b.txt", "text/plain", new MemoryStream("second"u8.ToArray()), null, null);
        }
        Assert.Equal(stores.Settings.Current.Store, await StorageOfAsync(provider, production, first.Id));

        // Installing the extension only lists its store; nothing changes until it is chosen.
        var option = Assert.Single(await stores.OptionsAsync(production.Name));
        Assert.Equal((code, "Memory store", true), (option.Code, option.Caption, option.Available));
        Assert.Null(await stores.ChoiceAsync(production.Name));

        // Its required settings come first; a secret is stored encrypted and never read back.
        var missing = await Assert.ThrowsAsync<PlatformException>(() => migrations.ChangeEnvironmentStoreAsync(production.Name, code));
        Assert.Contains(FileStoreErrors.InvalidSettings, missing.Message);
        await stores.SaveSettingAsync(production.Name, code, "Bucket", "b1");
        await stores.SaveSettingAsync(production.Name, code, "Token", "s3cret");
        await Assert.ThrowsAsync<FieldValidationException>(() => stores.SaveSettingAsync(production.Name, code, "Attempts", "many"));
        var shown = await stores.SettingsAsync(production.Name, code);
        Assert.Equal(("b1", true), (shown.Single(s => s.Name == "Bucket").Value, shown.Single(s => s.Name == "Bucket").HasValue));
        Assert.Equal((null, true), (shown.Single(s => s.Name == "Token").Value, shown.Single(s => s.Name == "Token").HasValue));
        await using (var scope = provider.CreateAsyncScope())
        await using (var control = registry.ControlPlane.CreateContext(scope.ServiceProvider.GetRequiredService<EntityHooksInterceptor>()))
            Assert.DoesNotContain("s3cret", (await control.Set<EnvironmentFileStore>().SingleAsync(s => s.Code == code)).Settings);

        // Choosing it queues a migration; the store cannot change again until it ends.
        await migrations.ChangeEnvironmentStoreAsync(production.Name, code);
        Assert.Equal(code, await stores.ChoiceAsync(production.Name));
        Assert.Equal(FileMigrationStatus.Pending, (await migrations.LatestAsync(production.Name))!.Status);
        var busy = await Assert.ThrowsAsync<PlatformException>(() => migrations.ChangeEnvironmentStoreAsync(production.Name, null));
        Assert.Contains(FileStoreErrors.MigrationRunning, busy.Message);

        // New files already go to the new store.
        DotFoundry.Files.StoredFileInfo third;
        await using (var session = PlatformServices.Session(provider, production, "Main"))
            third = await session.ServiceProvider.GetRequiredService<FileStorage>().SaveAsync("c.txt", "text/plain", new MemoryStream("third"u8.ToArray()), null, null);
        Assert.Equal(code, await StorageOfAsync(provider, production, third.Id));

        // The migration copies, verifies and records each file, then deletes the old copy.
        await RunMigrationsAsync(runner, clock);
        var done = (await migrations.LatestAsync(production.Name))!;
        Assert.Equal((FileMigrationStatus.Completed, 2, 2, 0), (done.Status, done.Total, done.Moved, done.Failed));
        Assert.Equal(3, objects.Keys.Count(k => k.StartsWith("b1:" + FileStorage.EnvironmentPrefix(production.DatabaseName))));
        await using (var session = PlatformServices.Session(provider, production, "Main"))
        {
            var files = session.ServiceProvider.GetRequiredService<FileStorage>();
            using var reader = new StreamReader((await files.DownloadAsync(first.Id))!.Content!);
            Assert.Equal("first", await reader.ReadToEndAsync());
        }
        foreach (var file in new[] { first, second, third })
            Assert.Equal(code, await StorageOfAsync(provider, production, file.Id));
        var old = stores.Settings.BuiltIn(stores.Settings.Current.Store)!;
        Assert.Null(await old.OpenReadAsync(FileStorage.KeyOf(production.DatabaseName, first.Id)));

        // The extension cannot be removed while its store holds files (DF0512).
        var without = MetadataCompiler.Compile(DynamicAssembly.Compile("t.stores.gone", """
            [Table("doc")] public class Doc : TableEntity { [Key, MaxLength(20), Field("no")] public string No { get; set; } = ""; }
            """));
        var guard = await Assert.ThrowsAsync<InvalidOperationException>(() => stores.EnsureAvailableAsync(production, without));
        Assert.Contains(FileStoreErrors.InUse, guard.Message);

        // Back to the platform's store: a file whose content no longer matches its record stays where it is and the
        // migration ends as failed, with the reason; retrying after fixing it moves it.
        var tampered = FileStorage.KeyOf(production.DatabaseName, second.Id);
        var original = objects["b1:" + tampered];
        objects["b1:" + tampered] = "changed"u8.ToArray();
        await migrations.ChangeEnvironmentStoreAsync(production.Name, null);
        await RunMigrationsAsync(runner, clock);
        var failed = (await migrations.LatestAsync(production.Name))!;
        Assert.Equal((FileMigrationStatus.Failed, 2, 1), (failed.Status, failed.Moved, failed.Failed));
        Assert.Contains(FileStoreErrors.VerificationFailed, failed.LastError);
        objects["b1:" + tampered] = original;
        await migrations.RetryAsync(production.Name);
        await RunMigrationsAsync(runner, clock);
        Assert.Equal(FileMigrationStatus.Completed, (await migrations.LatestAsync(production.Name))!.Status);
        Assert.DoesNotContain(objects.Keys, k => k.StartsWith("b1:" + FileStorage.EnvironmentPrefix(production.DatabaseName)));

        // A cancelled migration releases the lock.
        await migrations.ChangeEnvironmentStoreAsync(production.Name, code);
        await migrations.CancelAsync(production.Name);
        Assert.Equal(FileMigrationStatus.Cancelled, (await migrations.LatestAsync(production.Name))!.Status);
        await migrations.ChangeEnvironmentStoreAsync(production.Name, null);
    }

    private static async Task<string> StorageOfAsync(ServiceProvider provider, EnvironmentRuntime environment, Guid id)
    {
        await using var session = PlatformServices.Session(provider, environment, null);
        await using var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
        return await context.Set<StoredFile>().IgnoreQueryFilters().Where(f => f.Id == id).Select(f => f.Storage).SingleAsync();
    }

    /// <summary>Runs the pending migrations, moving the clock past the wait for other replicas at the end of each.</summary>
    private static async Task RunMigrationsAsync(FileMigrationRunner runner, FakeTimeProvider clock)
    {
        var run = runner.RunOnceAsync();
        while (!run.IsCompleted)
        {
            await Task.Delay(20);
            clock.Advance(TimeSpan.FromSeconds(30));
        }
        await run;
    }

    [Fact]
    public void The_private_network_allow_list_opens_only_what_it_lists()
    {
        Assert.Null(PrivateNetworkEntry.Parse("169.254.169.254", out var error));
        Assert.NotNull(error);
        Assert.Null(PrivateNetworkEntry.Parse("0.0.0.0/0", out _));        // includes loopback and link-local
        Assert.Null(PrivateNetworkEntry.Parse("127.0.0.1", out _));
        Assert.Null(PrivateNetworkEntry.Parse("localhost", out _));
        Assert.Null(PrivateNetworkEntry.Parse("10.0.0.0/33", out _));
        Assert.Null(PrivateNetworkEntry.Parse("not a host", out _));

        var policy = new PrivateNetworkPolicy([
            PrivateNetworkEntry.Parse("10.1.0.0/16", out _)!, PrivateNetworkEntry.Parse("NAS.example.internal", out _)!,
            PrivateNetworkEntry.Parse("*.storage.example.internal", out _)!]);
        Assert.True(policy.Allows("files.example.com", [IPAddress.Parse("93.184.216.34")]));
        Assert.True(policy.Allows("minio", [IPAddress.Parse("10.1.2.3")]));
        Assert.False(policy.Allows("minio", [IPAddress.Parse("10.2.0.1")]));
        Assert.False(policy.Allows("minio", [IPAddress.Parse("10.1.2.3"), IPAddress.Parse("192.168.1.1")]));
        Assert.True(policy.Allows("nas.example.internal", [IPAddress.Parse("192.168.1.10")]));
        Assert.True(policy.Allows("eu.storage.example.internal", [IPAddress.Parse("172.16.0.4")]));
        Assert.False(policy.Allows("storage.example.internal", [IPAddress.Parse("172.16.0.4")]));
        // A listed name that resolves to the server itself or to link-local addresses is still refused.
        Assert.False(policy.Allows("nas.example.internal", [IPAddress.Parse("127.0.0.1")]));
        Assert.False(policy.Allows("nas.example.internal", [IPAddress.Parse("169.254.169.254")]));
        Assert.False(PrivateNetworkPolicy.None.Allows("minio", [IPAddress.Parse("10.1.2.3")]));
    }

    [Fact]
    public async Task Settings_read_synchronously_do_not_hang_a_circuit_thread()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow));
        var registry = await PlatformServices.StartAsync(provider);
        var settings = ActivatorUtilities.CreateInstance<FileStorageSettingsService>(provider);
        var rules = provider.GetRequiredService<PrivateNetworkRules>();
        rules.Invalidate();
        // Both are cached; what matters is the first read, on a thread that runs continuations one at a time.
        await SingleThreadSynchronizationContext.RunAsync(async () =>
        {
            await Task.Yield();
            Assert.Equal(FileStoreCodes.Database, settings.Current.Store);
            Assert.False(rules.PolicyFor(registry.Default.Name).Allows("x", [IPAddress.Parse("10.77.0.7")]));
        }, TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task Private_network_entries_apply_to_the_whole_platform_or_to_one_environment()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow));
        var registry = await PlatformServices.StartAsync(provider);
        var rules = provider.GetRequiredService<PrivateNetworkRules>();
        var invalid = await Assert.ThrowsAsync<FieldValidationException>(() => rules.SaveAsync(new PrivateNetworkRule { Entry = "169.254.0.0/16" }));
        Assert.Contains(FileStoreErrors.InvalidPrivateAddress, invalid.Message);
        await Assert.ThrowsAsync<FieldValidationException>(() => rules.SaveAsync(new PrivateNetworkRule { Entry = "10.0.0.1", Environment = "nowhere" }));

        await rules.SaveAsync(new PrivateNetworkRule { Entry = "10.9.0.0/24" });
        var own = await rules.SaveAsync(new PrivateNetworkRule { Entry = " MinIO.Example.Internal ", Environment = registry.Default.Name, Description = "Files" });
        Assert.Equal("minio.example.internal", own.Entry);
        Assert.True(rules.PolicyFor("other").Allows("x", [IPAddress.Parse("10.9.0.7")]));
        Assert.False(rules.PolicyFor("other").Allows("minio.example.internal", [IPAddress.Parse("10.8.0.7")]));
        Assert.True(rules.PolicyFor(registry.Default.Name).Allows("minio.example.internal", [IPAddress.Parse("10.8.0.7")]));

        await rules.DeleteAsync(own.Id);
        Assert.False(rules.PolicyFor(registry.Default.Name).Allows("minio.example.internal", [IPAddress.Parse("10.8.0.7")]));
    }
}
