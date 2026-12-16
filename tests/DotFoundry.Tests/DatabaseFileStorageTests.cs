using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using DotFoundry.ControlPlane;
using Customer = Acme.Customers.Customer;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Storage;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// The default file store: objects inside each environment's database, read in pieces, carried along when the database is
/// copied, sent to the recycle bin or backed up, and files left by the local store moved in at startup.
/// </summary>
public class DatabaseFileStorageTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task The_database_store_meets_the_store_contract()
    {
        pg.SkipIfUnavailable();
        var store = await StoreAsync("a", "ab", "c");
        Assert.True(((IBlobStore)store).StoredWithEnvironmentDatabase);
        await FileStorageTests.BlobStoreContract(store);
        Assert.Null(await store.DownloadUriAsync("env/a/files/x", "x.txt", "text/plain"));
        await Assert.ThrowsAsync<StorageException>(() => store.PutAsync("env/a/../escape", new MemoryStream([1]), 1, "application/octet-stream"));
        await Assert.ThrowsAsync<StorageException>(() => store.ListAsync("env/").ToListAsync().AsTask());
    }

    [Fact]
    public async Task Large_files_are_stored_in_pieces_and_read_back_with_seeking()
    {
        pg.SkipIfUnavailable();
        var store = await StoreAsync("big");
        var content = new byte[DatabaseBlobStore.ChunkSize * 2 + 12345];
        new Random(7).NextBytes(content);
        // A source that cannot seek, as an upload from the browser.
        await store.PutAsync("env/big/files/one", new ForwardOnlyStream(content), content.Length, "application/octet-stream");

        await using (var read = await store.OpenReadAsync("env/big/files/one"))
        {
            Assert.NotNull(read);
            Assert.True(read.CanSeek);
            Assert.Equal(content.Length, read.Length);
            using var all = new MemoryStream();
            await read.CopyToAsync(all);
            Assert.Equal(content, all.ToArray());

            // A byte range that crosses two pieces.
            read.Position = DatabaseBlobStore.ChunkSize - 10;
            var range = new byte[20];
            await read.ReadExactlyAsync(range);
            Assert.Equal(content.AsSpan(DatabaseBlobStore.ChunkSize - 10, 20).ToArray(), range);
        }
        var listed = Assert.Single(await store.ListAsync("env/big/files/").ToListAsync());
        Assert.Equal(content.Length, listed.Size);

        // Writing again replaces the whole object; a copy inside the same database is done by the server.
        await store.PutAsync("env/big/files/one", new MemoryStream("short"u8.ToArray()), 5, "text/plain");
        Assert.Equal(1, await store.CopyPrefixAsync("env/big/files/", "env/big/copies/"));
        await using (var copy = await store.OpenReadAsync("env/big/copies/one"))
        using (var reader = new StreamReader(copy!))
            Assert.Equal("short", await reader.ReadToEndAsync());
        await using var connection = new NpgsqlConnection(ConnectionFor("big"));
        await connection.OpenAsync();
        await using var pieces = new NpgsqlCommand("select count(*) from dotfoundry.storage_chunk", connection);
        Assert.Equal(2L, await pieces.ExecuteScalarAsync());
    }

    [Fact]
    public async Task A_database_created_again_under_the_same_name_gets_its_tables_again()
    {
        pg.SkipIfUnavailable();
        var store = await StoreAsync("again");
        await store.PutAsync("env/again/files/one", new MemoryStream([1, 2, 3]), 3, "application/octet-stream");
        await DropAsync("again");
        await CreateAsync("again");
        Assert.Null(await store.OpenReadAsync("env/again/files/one"));
        await store.PutAsync("env/again/files/one", new MemoryStream([4]), 1, "application/octet-stream");
        Assert.Single(await store.ListAsync("env/again/").ToListAsync());
    }

    [Fact]
    public async Task Files_left_by_the_local_store_are_moved_into_their_environment_database()
    {
        pg.SkipIfUnavailable();
        var store = await StoreAsync("moved");
        var root = Path.Combine(Path.GetTempPath(), "dotfoundry-tests", "import-" + Guid.NewGuid().ToString("N"));
        var local = new LocalDiskBlobStore(root);
        try
        {
            await local.PutAsync("env/moved/files/one", new MemoryStream("one"u8.ToArray()), 3, "text/plain");
            await local.PutAsync("env/other/files/two", new MemoryStream("two"u8.ToArray()), 3, "text/plain");

            Assert.Equal(1, await store.ImportAsync(local, ["moved"], NullLogger.Instance));

            await using (var read = await store.OpenReadAsync("env/moved/files/one"))
            using (var reader = new StreamReader(read!))
                Assert.Equal("one", await reader.ReadToEndAsync());
            Assert.Empty(await local.ListAsync("env/moved/").ToListAsync());
            // Files of an environment that is not loaded stay where they are.
            Assert.Single(await local.ListAsync("env/other/").ToListAsync());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Files_travel_with_the_database_when_an_environment_is_copied_trashed_and_purged()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero));
        await using var provider = PlatformServices.Build(pg, clock,
            services => services.AddSingleton<IBlobStore>(sp => new DatabaseBlobStore(sp.GetRequiredService<EnvironmentRegistry>().StorageConnectionStringFor)),
            typeof(Customer).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        var provisioner = provider.GetRequiredService<EnvironmentProvisioner>();
        var production = registry.Default;
        await using (var session = PlatformServices.Session(provider, production, "Main"))
        {
            await using var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
            context.Add(new Customer { No = "P001", Name = "With a contract" });
            await context.SaveChangesAsync();
            var customer = await context.Set<Customer>().SingleAsync();
            await session.ServiceProvider.GetRequiredService<DotFoundry.Files.IFileStorage>().AttachAsync(customer, "contract.txt", "text/plain", new MemoryStream("signed"u8.ToArray()));
        }
        // The content is in the environment's own tables, written with its role.
        await using (var connection = new NpgsqlConnection(production.ConnectionString))
        {
            await connection.OpenAsync();
            await using var owner = new NpgsqlCommand("select tableowner from pg_tables where schemaname = 'dotfoundry' and tablename = 'storage_chunk'", connection);
            Assert.Equal(new NpgsqlConnectionStringBuilder(production.ConnectionString).Username, await owner.ExecuteScalarAsync());
        }

        await using var control = PlatformServices.Session(provider, registry.ControlPlane, company: null);
        var service = control.ServiceProvider.GetRequiredService<ControlPlaneService>();
        await service.RequestCopyAsync("production", "sandbox", EnvironmentType.Sandbox);
        await provisioner.CopyAsync("production", "sandbox");
        var copy = Assert.Single(await service.ListEnvironmentsAsync(), e => e.Environment.Name == "sandbox");
        Assert.Equal(EnvironmentState.Active, copy.Environment.State);
        Assert.Contains("(1 files)", copy.Environment.StatusMessage);
        await using (var session = PlatformServices.Session(provider, registry.Find("sandbox")!, "Main"))
        {
            await using var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
            var files = session.ServiceProvider.GetRequiredService<DotFoundry.Files.IFileStorage>();
            var attachment = Assert.Single(await files.AttachmentsAsync(await context.Set<Customer>().SingleAsync()));
            using var reader = new StreamReader(await files.OpenReadAsync(attachment.Id));
            Assert.Equal("signed", await reader.ReadToEndAsync());
            // The copy's files are its own: replacing one leaves production's untouched.
            await files.DeleteAsync(attachment.Id);
            await files.AttachAsync(await context.Set<Customer>().SingleAsync(), "contract-v2.txt", "text/plain", new MemoryStream("signed again"u8.ToArray()));
        }
        var blobs = provider.GetRequiredService<IBlobStore>();
        Assert.Single(await blobs.ListAsync(FileStorage.EnvironmentPrefix(production.DatabaseName)).ToListAsync());

        // Deleting sends the database, files included, to the recycle bin.
        await service.RequestDeleteAsync("sandbox");
        await provisioner.DeleteAsync("sandbox");
        var snapshots = provider.GetRequiredService<EnvironmentSnapshots>();
        var trash = Assert.Single(await snapshots.ListAsync(), s => s.Kind == SnapshotKind.Trash);
        Assert.Single(await blobs.ListAsync(FileStorage.EnvironmentPrefix(trash.Database)).ToListAsync());
        clock.Advance(TimeSpan.FromDays(8));
        await snapshots.PurgeAsync(CancellationToken.None);
        Assert.Empty(await snapshots.ListAsync());
        Assert.Single(await blobs.ListAsync(FileStorage.EnvironmentPrefix(production.DatabaseName)).ToListAsync());
    }

    private string Database(string name) => $"{pg.DatabaseName}_{name}";

    private string ConnectionFor(string name) => new NpgsqlConnectionStringBuilder(pg.ConnectionString) { Database = Database(name) }.ConnectionString;

    /// <summary>A store whose environment databases are <c>{test database}_{name}</c>, created empty.</summary>
    private async Task<DatabaseBlobStore> StoreAsync(params string[] names)
    {
        foreach (var name in names) await CreateAsync(name);
        return new DatabaseBlobStore(database => ConnectionFor(database.StartsWith(pg.DatabaseName + "_", StringComparison.Ordinal) ? database[(pg.DatabaseName.Length + 1)..] : database));
    }

    private Task CreateAsync(string name) => AdminAsync($"create database \"{Database(name)}\"");

    private async Task DropAsync(string name)
    {
        NpgsqlConnection.ClearAllPools();
        await AdminAsync($"drop database \"{Database(name)}\" with (force)");
    }

    private async Task AdminAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(pg.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class ForwardOnlyStream(byte[] content) : MemoryStream(content)
    {
        public override bool CanSeek => false;
    }
}
