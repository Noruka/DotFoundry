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
/// Una base de datos vacía por clase de pruebas (<c>IClassFixture</c>), creada con la conexión de administrador de
/// <c>DOTFOUNDRY_TEST_PG</c> y borrada al terminar. Sin la variable, las pruebas con PostgreSQL se saltan.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string EnvironmentVariable = "DOTFOUNDRY_TEST_PG";
    private readonly string? _admin = Environment.GetEnvironmentVariable(EnvironmentVariable);
    private readonly string _database = $"dotfoundry_test_{Guid.NewGuid():N}"[..38]; // 22 cifras: con «_default_production» cabe en los 63 caracteres de PostgreSQL

    public bool IsAvailable => !string.IsNullOrWhiteSpace(_admin);
    public string ConnectionString { get; private set; } = string.Empty;

    public void SkipIfUnavailable() => Assert.SkipUnless(IsAvailable, $"Define {EnvironmentVariable} para las pruebas con PostgreSQL.");

    public async ValueTask InitializeAsync()
    {
        if (!IsAvailable) return;
        await using var connection = new NpgsqlConnection(_admin);
        await connection.OpenAsync();
        await using var cmd = new NpgsqlCommand($"create database \"{_database}\"", connection);
        await cmd.ExecuteNonQueryAsync();
        ConnectionString = new NpgsqlConnectionStringBuilder(_admin) { Database = _database }.ConnectionString;
    }

    /// <summary>Nombre de la base de datos de la prueba; las bases de los entornos que cree la prueba llevan este prefijo y se borran con ella.</summary>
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
    }

    /// <summary>Empresa con la que trabajan los contextos de prueba salvo que se pida otra (o null para ver todas).</summary>
    public const string Company = "Main";

    /// <summary>Un contexto sobre el modelo dado, con el interceptor de ganchos, el usuario de desarrollo y la empresa <see cref="Company"/>.</summary>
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
