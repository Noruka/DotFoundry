using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Runtime;

namespace DotFoundry.Tests.Support;

/// <summary>
/// An empty database per test class (<c>IClassFixture</c>), created with the admin connection from
/// <c>DOTFOUNDRY_TEST_PG</c> and dropped at the end. Without the variable, PostgreSQL tests are skipped.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string EnvironmentVariable = "DOTFOUNDRY_TEST_PG";
    private readonly string? _admin = Environment.GetEnvironmentVariable(EnvironmentVariable);
    private readonly string _database = $"dotfoundry_test_{Guid.NewGuid():N}"[..38]; // 22 digits: with "_default_production" it fits PostgreSQL's 63 characters

    public bool IsAvailable => !string.IsNullOrWhiteSpace(_admin);
    public string ConnectionString { get; private set; } = string.Empty;

    public void SkipIfUnavailable() => Assert.SkipUnless(IsAvailable, $"Set {EnvironmentVariable} to run the PostgreSQL tests.");

    public async ValueTask InitializeAsync()
    {
        if (!IsAvailable) return;
        await using var connection = new NpgsqlConnection(_admin);
        await connection.OpenAsync();
        await using var cmd = new NpgsqlCommand($"create database \"{_database}\"", connection);
        await cmd.ExecuteNonQueryAsync();
        ConnectionString = new NpgsqlConnectionStringBuilder(_admin) { Database = _database }.ConnectionString;
    }

    /// <summary>
    /// The test database name; the environment databases the test creates carry this prefix and are dropped with it.
    /// </summary>
    public string DatabaseName => _database;

    public async ValueTask DisposeAsync()
    {
        if (!IsAvailable) return;
        NpgsqlConnection.ClearAllPools();
        await using var connection = new NpgsqlConnection(_admin);
        await connection.OpenAsync();
        var databases = new List<string>();
        await using (var list = new NpgsqlCommand("select datname from pg_database where datname like @prefix", connection))
        {
            list.Parameters.AddWithValue("prefix", _database + "%");
            await using var reader = await list.ExecuteReaderAsync();
            while (await reader.ReadAsync()) databases.Add(reader.GetString(0));
        }
        foreach (var database in databases)
        {
            await using var cmd = new NpgsqlCommand($"drop database \"{database}\" with (force)", connection);
            await cmd.ExecuteNonQueryAsync();
        }
        // Each environment database had a role of the same name (EnvironmentDatabaseRoles).
        var roles = new List<string>();
        await using (var list = new NpgsqlCommand("select rolname from pg_roles where rolname like @prefix", connection))
        {
            list.Parameters.AddWithValue("prefix", _database + "%");
            await using var reader = await list.ExecuteReaderAsync();
            while (await reader.ReadAsync()) roles.Add(reader.GetString(0));
        }
        foreach (var role in roles)
        {
            await using var dropRole = new NpgsqlCommand($"drop role if exists \"{role}\"", connection);
            await dropRole.ExecuteNonQueryAsync();
        }
    }

    /// <summary>The company test contexts work with unless another is requested (or null to see all).</summary>
    public const string Company = "Main";

    /// <summary>
    /// A context over the given model, with the hooks interceptor, the development user and the company
    /// <see cref="Company"/>.
    /// </summary>
    public PlatformDbContext CreateContext(MetadataModel model, ICurrentUser? user = null, TimeProvider? time = null, string? company = Company)
    {
        var options = new DbContextOptionsBuilder<PlatformDbContext>()
            .UseNpgsql(ConnectionString)
            .ReplaceService<IModelCacheKeyFactory, FingerprintModelCacheKeyFactory>()
            .AddInterceptors(new EntityHooksInterceptor(user ?? new DevelopmentUser(), time ?? TimeProvider.System), Locking, LockingInterceptor.Queries, DotFoundry.Data.Querying.CalculatedFieldsQueries.Instance)
            .Options;
        return new PlatformDbContext(options, new MetadataModelProvider(model)) { CurrentCompany = company, Numbering = Runtime.NumberSeries.NumberSeriesKeys.Instance, Attachments = Runtime.Storage.StoredFileAttachments.Instance, ComputedFields = Runtime.Extensibility.CodeComputedFields.Instance };
    }

    private static readonly LockingInterceptor Locking = new(TimeSpan.FromSeconds(10));

    public SchemaSynchronizer Synchronizer(PlatformDbContext context) => new(context, NullLogger<SchemaSynchronizer>.Instance);
}
