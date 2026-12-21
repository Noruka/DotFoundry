using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using DotFoundry.ControlPlane;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Environments;
using DotFoundry.Testing;
using DotFoundry.Tests.Support;
using Customer = Acme.Customers.Customer;

namespace DotFoundry.Tests;

/// <summary>
/// Each environment reaches PostgreSQL with its own role, which owns its database and cannot open any other: neither
/// another environment's, nor the control plane's, nor a backup. Checked with a superuser platform connection (the test
/// default) and with a platform user that only has CREATEDB and CREATEROLE.
/// </summary>
public class EnvironmentDatabaseRolesTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Each_environment_connects_with_its_own_role_that_cannot_open_other_databases()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow), typeof(Customer).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        Assert.True(registry.ConnectsAsSuperuser);
        Assert.Contains(registry.IsolationWarningsOf("production"), w => w.Contains("DF0125"));

        await CreateEnvironmentAsync(provider, "other");
        var production = registry.Find("production")!;
        var other = registry.Find("other")!;
        await AssertIsolatedAsync(production, other, pg.ConnectionString);
        await AssertIsolatedAsync(other, production, pg.ConnectionString);

        // The environment's own work (schema sync, data) runs with that role, so it owns what it creates.
        await AssertOwnsEverythingAsync(pg.ConnectionString, production.DatabaseName);
    }

    [Fact]
    public async Task Databases_from_before_roles_are_migrated_on_the_next_start()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        string database;
        await using (var provider = PlatformServices.Build(pg, clock, typeof(Customer).Assembly))
        {
            var registry = await PlatformServices.StartAsync(provider);
            database = registry.Find("production")!.DatabaseName;
        }
        // As it was before roles existed: owned by the platform user, open to PUBLIC, no stored password.
        NpgsqlConnection.ClearAllPools();
        await using (var admin = await OpenAsync(pg.ConnectionString))
        {
            await ExecuteAsync(admin, $"alter database \"{database}\" owner to current_user");
            await ExecuteAsync(admin, $"grant connect, temporary on database \"{database}\" to public");
            await ExecuteAsync(admin, "update dotfoundry_control.environment set database_password = null");
        }
        await using (var inside = await OpenAsync(new NpgsqlConnectionStringBuilder(pg.ConnectionString) { Database = database, Pooling = false }.ConnectionString))
            await ExecuteAsync(inside, $"reassign owned by \"{database}\" to current_user");

        await using (var provider = PlatformServices.Build(pg, clock, typeof(Customer).Assembly))
        {
            var registry = await PlatformServices.StartAsync(provider);
            var production = registry.Find("production")!;
            Assert.Equal(database, new NpgsqlConnectionStringBuilder(production.ConnectionString).Username);
            Assert.DoesNotContain(registry.IsolationWarningsOf("production"), w => w.Contains("DF0129"));
            await AssertOwnsEverythingAsync(pg.ConnectionString, database);
            await using var admin = await OpenAsync(pg.ConnectionString);
            Assert.False(await ScalarAsync<bool>(admin, $"select has_database_privilege('public', '{database}', 'connect')"));
            Assert.StartsWith("CfDJ8", await ScalarAsync<string>(admin, "select database_password from dotfoundry_control.environment where name = 'production'"));
        }
    }

    [Fact]
    public async Task Copies_backups_and_deleted_environments_stay_closed_to_other_roles()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var provider = PlatformServices.Build(pg, clock, typeof(Customer).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Find("production")!;

        // A copy gets its own role and owns everything it brought from the source.
        await using (var control = PlatformServices.Session(provider, registry.ControlPlane, company: null))
            await control.ServiceProvider.GetRequiredService<ControlPlaneService>().RequestCopyAsync("production", "copy", EnvironmentType.Sandbox);
        await provider.GetRequiredService<EnvironmentProvisioner>().CopyAsync("production", "copy");
        var copy = registry.Find("copy")!;
        Assert.Equal(copy.DatabaseName, new NpgsqlConnectionStringBuilder(copy.ConnectionString).Username);
        await AssertOwnsEverythingAsync(pg.ConnectionString, copy.DatabaseName);
        await AssertIsolatedAsync(copy, production, pg.ConnectionString);

        // A backup is a new database: no environment role opens it, not even the one it was copied from.
        var backup = await provider.GetRequiredService<EnvironmentSnapshots>().BackupAsync(production, "a test");
        await AssertCannotConnectAsync(production.ConnectionString, backup);
        await AssertCannotConnectAsync(copy.ConnectionString, backup);

        // A deleted environment's role can no longer sign in.
        var copyConnection = copy.ConnectionString;
        await provider.GetRequiredService<EnvironmentProvisioner>().DeleteAsync("copy");
        NpgsqlConnection.ClearAllPools();
        var refused = await Assert.ThrowsAsync<PostgresException>(() => OpenAsync(copyConnection));
        Assert.Equal(PostgresErrorCodes.InvalidAuthorizationSpecification, refused.SqlState);
    }

    [Fact]
    public async Task A_platform_user_without_superuser_creates_and_administers_the_roles()
    {
        pg.SkipIfUnavailable();
        var platformUser = pg.DatabaseName + "_platform";
        var control = pg.DatabaseName + "_np";
        const string password = "platform-test-password";
        await using (var admin = await OpenAsync(pg.ConnectionString))
        {
            await ExecuteAsync(admin, $"create role \"{platformUser}\" login createdb createrole password '{password}'");
            await ExecuteAsync(admin, $"create database \"{control}\" owner \"{platformUser}\"");
        }
        var connection = new NpgsqlConnectionStringBuilder(pg.ConnectionString) { Database = control, Username = platformUser, Password = password }.ConnectionString;
        var services = new ServiceCollection();
        var options = new PlatformOptions { EnvironmentDatabasePrefix = control + "_", BackupBeforeUpgrade = false };
        options.Extensions.Add(typeof(Customer).Assembly);
        services.AddDotFoundryTestPlatform(options, connection, new FakeTimeProvider(DateTimeOffset.UtcNow), Path.Combine(Path.GetTempPath(), "dotfoundry-tests", control));
        await using var provider = services.BuildServiceProvider();
        var registry = await PlatformServices.StartAsync(provider);

        Assert.False(registry.ConnectsAsSuperuser);
        Assert.Empty(registry.IsolationWarningsOf("production"));
        await CreateEnvironmentAsync(provider, "other");
        var production = registry.Find("production")!;
        var other = registry.Find("other")!;
        await AssertIsolatedAsync(production, other, connection);
        await AssertOwnsEverythingAsync(pg.ConnectionString, production.DatabaseName);

        // The platform keeps administering the databases through its membership in the roles.
        var backup = await provider.GetRequiredService<EnvironmentSnapshots>().BackupAsync(production, "a test");
        await AssertCannotConnectAsync(production.ConnectionString, backup);
        await provider.GetRequiredService<EnvironmentProvisioner>().DeleteAsync("other");
        Assert.Null(registry.Find("other"));
    }

    [Fact]
    public async Task A_platform_configured_with_a_superuser_moves_itself_to_an_application_role()
    {
        pg.SkipIfUnavailable();
        var superuser = pg.DatabaseName + "_su";
        var control = pg.DatabaseName + "_su_control";
        const string password = "superuser-test-password";
        await using (var admin = await OpenAsync(pg.ConnectionString))
        {
            await ExecuteAsync(admin, $"create role \"{superuser}\" login superuser password '{password}'");
            await ExecuteAsync(admin, $"create database \"{control}\" owner \"{superuser}\"");
        }
        var configured = new NpgsqlConnectionStringBuilder(pg.ConnectionString) { Database = control, Username = superuser, Password = password }.ConnectionString;
        var prefix = control + "_";

        // An instance that has been running as a superuser: the control plane and an environment already exist.
        string production;
        await using (var before = BuildAs(configured, prefix, control + "_1"))
        {
            var registry = await PlatformServices.StartAsync(before);
            Assert.True(registry.ConnectsAsSuperuser);
            production = registry.Find("production")!.DatabaseName;
            await before.GetRequiredService<EnvironmentSnapshots>().BackupAsync(registry.Find("production")!, "before the move");
        }
        NpgsqlConnection.ClearAllPools();

        var application = await new EnvironmentDatabaseRoles(configured).ApplicationRoleAsync(prefix, CancellationToken.None);
        Assert.NotNull(application);
        Assert.Equal(superuser + EnvironmentDatabaseRoles.ApplicationRoleSuffix, new NpgsqlConnectionStringBuilder(application).Username);
        // Its own password, derived from the superuser's: knowing it does not give the superuser's.
        var applicationPassword = new NpgsqlConnectionStringBuilder(application).Password;
        Assert.False(string.IsNullOrEmpty(applicationPassword));
        Assert.NotEqual(password, applicationPassword);
        Assert.Equal(EnvironmentDatabaseRoles.ApplicationPassword(password, superuser + EnvironmentDatabaseRoles.ApplicationRoleSuffix), applicationPassword);
        // Idempotent: the next start does the same without failing, and a non-superuser is left as it is.
        Assert.Equal(application, await new EnvironmentDatabaseRoles(configured).ApplicationRoleAsync(prefix, CancellationToken.None));
        Assert.Null(await new EnvironmentDatabaseRoles(application).ApplicationRoleAsync(prefix, CancellationToken.None));

        await using var after = BuildAs(application!, prefix, control + "_2");
        var started = await PlatformServices.StartAsync(after);
        Assert.False(started.ConnectsAsSuperuser);
        Assert.True(started.IsolationWarningsOf("production").Count == 0, string.Join(" | ", started.IsolationWarningsOf("production")));
        await using (var connection = await OpenAsync(application!))
            Assert.Equal(0L, await ScalarAsync<long>(connection, "select count(*) from pg_tables where schemaname not in ('pg_catalog', 'information_schema') and tableowner <> current_user"));
        await CreateEnvironmentAsync(after, "other");
        var backup = await after.GetRequiredService<EnvironmentSnapshots>().BackupAsync(started.Find("production")!, "after the move");
        await AssertCannotConnectAsync(started.Find("production")!.ConnectionString, backup);
        await after.GetRequiredService<EnvironmentProvisioner>().DeleteAsync("other");
        Assert.Equal(production, started.Find("production")!.DatabaseName);
    }

    private static ServiceProvider BuildAs(string connection, string prefix, string keys)
    {
        var services = new ServiceCollection();
        var options = new PlatformOptions { EnvironmentDatabasePrefix = prefix, BackupBeforeUpgrade = false };
        options.Extensions.Add(typeof(Customer).Assembly);
        services.AddDotFoundryTestPlatform(options, connection, new FakeTimeProvider(DateTimeOffset.UtcNow), Path.Combine(Path.GetTempPath(), "dotfoundry-tests", keys));
        return services.BuildServiceProvider();
    }

    private static async Task CreateEnvironmentAsync(ServiceProvider provider, string name)
    {
        var registry = provider.GetRequiredService<EnvironmentRegistry>();
        await using (var control = PlatformServices.Session(provider, registry.ControlPlane, company: null))
            await control.ServiceProvider.GetRequiredService<ControlPlaneService>().RequestCreateAsync("default", name, EnvironmentType.Sandbox, "Main");
        await provider.GetRequiredService<EnvironmentProvisioner>().CreateAsync(name, "Main");
        Assert.NotNull(registry.Find(name));
    }

    /// <summary>
    /// The environment's connection uses its own role, which has no special attribute, cannot read server files and cannot
    /// connect to the other environment or the control plane.
    /// </summary>
    private static async Task AssertIsolatedAsync(EnvironmentRuntime environment, EnvironmentRuntime other, string controlConnection)
    {
        var own = new NpgsqlConnectionStringBuilder(environment.ConnectionString);
        Assert.Equal(environment.DatabaseName, own.Username);
        await using (var connection = await OpenAsync(environment.ConnectionString))
        {
            Assert.Equal(environment.DatabaseName, await ScalarAsync<string>(connection, "select current_user"));
            Assert.False(await ScalarAsync<bool>(connection, "select rolsuper or rolcreatedb or rolcreaterole or rolbypassrls from pg_roles where rolname = current_user"));
            var files = await Assert.ThrowsAsync<PostgresException>(() => ScalarAsync<string>(connection, "select pg_read_file('/etc/hostname')"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, files.SqlState);
        }
        await AssertCannotConnectAsync(environment.ConnectionString, other.DatabaseName);
        await AssertCannotConnectAsync(environment.ConnectionString, new NpgsqlConnectionStringBuilder(controlConnection).Database!);
    }

    private static async Task AssertCannotConnectAsync(string connectionString, string database)
    {
        var elsewhere = new NpgsqlConnectionStringBuilder(connectionString) { Database = database, Pooling = false }.ConnectionString;
        var refused = await Assert.ThrowsAsync<PostgresException>(() => OpenAsync(elsewhere));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
    }

    /// <summary>The database and every table, view and sequence outside the system schemas belong to the environment's role.</summary>
    private static async Task AssertOwnsEverythingAsync(string adminConnection, string database)
    {
        await using (var connection = await OpenAsync(new NpgsqlConnectionStringBuilder(adminConnection) { Database = database, Pooling = false }.ConnectionString))
        {
            Assert.Equal(database, await ScalarAsync<string>(connection, "select pg_get_userbyid(datdba) from pg_database where datname = current_database()"));
            var tables = await ScalarAsync<long>(connection, "select count(*) from pg_class c join pg_namespace n on n.oid = c.relnamespace where n.nspname not like 'pg\\_%' and n.nspname <> 'information_schema' and c.relkind in ('r', 'v', 'S')");
            Assert.True(tables > 0);
            var foreign = await ScalarAsync<long>(connection, $"select count(*) from pg_class c join pg_namespace n on n.oid = c.relnamespace where n.nspname not like 'pg\\_%' and n.nspname <> 'information_schema' and c.relkind in ('r', 'v', 'S') and pg_get_userbyid(c.relowner) <> '{database}'");
            Assert.Equal(0, foreign);
        }
        // A closed connection's backend exits shortly after; until then a platform user that is not a superuser cannot
        // terminate this superuser session, and a backup of the database would fail.
        await using var admin = await OpenAsync(adminConnection);
        for (var attempt = 0; attempt < 100; attempt++)
        {
            await using var cmd = new NpgsqlCommand("select count(*) from pg_stat_activity where datname = @name and usename = current_user", admin);
            cmd.Parameters.AddWithValue("name", database);
            if ((long)(await cmd.ExecuteScalarAsync())! == 0)
                return;
            await Task.Delay(50);
        }
    }

    private static async Task<NpgsqlConnection> OpenAsync(string connectionString)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }
}
