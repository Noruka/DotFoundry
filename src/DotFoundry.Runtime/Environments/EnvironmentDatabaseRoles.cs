using System.Text;
using System.Security.Cryptography;
using Npgsql;

namespace DotFoundry.Runtime.Environments;

/// <summary>
/// Each environment connects to PostgreSQL with its own role, named like its database. The role owns that database and
/// everything in it, has no other attribute (no superuser, no CREATEDB, no CREATEROLE) and cannot connect to any other
/// database, because CONNECT is revoked from PUBLIC on every database the platform manages. Code running in one
/// environment therefore cannot reach another environment or the control plane through the database, even with a
/// connection of its own. The platform's user (the control plane connection) creates the roles and keeps membership in
/// them to administer the databases (create, copy, back up, delete).
/// </summary>
public sealed class EnvironmentDatabaseRoles(string adminConnectionString)
{
    /// <summary>Comment on every environment role, so operators and scripts can find them.</summary>
    public const string RoleComment = "dotfoundry:environment";

    /// <summary>Whether the platform's user is a PostgreSQL superuser.</summary>
    public async Task<bool> IsSuperuserAsync(CancellationToken cancellationToken)
    {
        await using var admin = await OpenAsync(adminConnectionString, cancellationToken);
        await using var command = new NpgsqlCommand("select rolsuper from pg_roles where rolname = current_user", admin);
        return await command.ExecuteScalarAsync(cancellationToken) is true;
    }

    /// <summary>A new random password (URL-safe base64, so it can be written as an SQL literal without escaping).</summary>
    public static string NewPassword() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// Creates or updates the role of <paramref name="database"/> with <paramref name="password"/> and makes it the owner of
    /// the database and of every object in it; then only that role (and the platform) can connect. Idempotent: it runs on
    /// every load, so it also migrates databases created before roles existed and repairs a copied or restored database.
    /// </summary>
    public async Task EnsureAsync(string database, string password, CancellationToken cancellationToken)
    {
        var role = database;
        await using (var admin = await OpenAsync(adminConnectionString, cancellationToken))
        {
            var (superuser, version) = await ServerAsync(admin, cancellationToken);
            await using (var exists = new NpgsqlCommand("select 1 from pg_roles where rolname = @role", admin))
            {
                exists.Parameters.AddWithValue("role", role);
                if (await exists.ExecuteScalarAsync(cancellationToken) is null)
                    await ExecuteAsync(admin, $"create role {Identifier(role)} nosuperuser nocreatedb nocreaterole noreplication nobypassrls noinherit", cancellationToken);
            }
            await ExecuteAsync(admin, $"alter role {Identifier(role)} login password {Literal(password)}", cancellationToken);
            await ExecuteAsync(admin, $"comment on role {Identifier(role)} is {Literal(RoleComment)}", cancellationToken);
            // A non-superuser platform user needs membership to own the database for the role and to administer it later.
            if (!superuser)
                await ExecuteAsync(admin, version >= 160000
                    ? $"grant {Identifier(role)} to current_user with inherit true, set true"
                    : $"grant {Identifier(role)} to current_user", cancellationToken);
            await ExecuteAsync(admin, $"alter database {Identifier(database)} owner to {Identifier(role)}", cancellationToken);
            await ExecuteAsync(admin, $"revoke connect, temporary on database {Identifier(database)} from public", cancellationToken);
        }
        var inside = new NpgsqlConnectionStringBuilder(adminConnectionString) { Database = database, Pooling = false }.ConnectionString;
        await using (var connection = await OpenAsync(inside, cancellationToken))
            await ExecuteAsync(connection, TakeOwnership(role), cancellationToken);
    }

    /// <summary>Stops a deleted environment's role from signing in (its database goes to the trash and is dropped later).</summary>
    public async Task DisableAsync(string database, CancellationToken cancellationToken)
    {
        await using var admin = await OpenAsync(adminConnectionString, cancellationToken);
        if (await RoleExistsAsync(admin, database, cancellationToken))
            await ExecuteAsync(admin, $"alter role {Identifier(database)} nologin", cancellationToken);
    }

    /// <summary>Drops the role of a database that no longer exists; a role that still owns something elsewhere is kept.</summary>
    public async Task<bool> DropIfUnusedAsync(string database, CancellationToken cancellationToken)
    {
        await using var admin = await OpenAsync(adminConnectionString, cancellationToken);
        if (!await RoleExistsAsync(admin, database, cancellationToken))
            return false;
        await using (var inUse = new NpgsqlCommand("select 1 from pg_database where datname = @name or datdba = (select oid from pg_roles where rolname = @name)", admin))
        {
            inUse.Parameters.AddWithValue("name", database);
            if (await inUse.ExecuteScalarAsync(cancellationToken) is not null)
                return false;
        }
        try
        {
            await ExecuteAsync(admin, $"drop role {Identifier(database)}", cancellationToken);
            return true;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.DependentObjectsStillExist)
        {
            return false;
        }
    }

    /// <summary>Lets only the owner (and superusers) connect to a database the platform manages: the control plane, a backup.</summary>
    public async Task RevokePublicConnectAsync(string database, CancellationToken cancellationToken)
    {
        await using var admin = await OpenAsync(adminConnectionString, cancellationToken);
        await ExecuteAsync(admin, $"revoke connect, temporary on database {Identifier(database)} from public", cancellationToken);
    }

    /// <summary>
    /// Gives the role every schema, table, view, sequence, routine and type of the database that is not part of PostgreSQL
    /// or of an extension: what the platform created before the role existed, or what another role owned in a copy.
    /// Sequences that belong to a column and composite row types follow their table.
    /// </summary>
    private static string TakeOwnership(string role) => $$"""
        do $own$
        declare
          target name := {{Literal(role)}};
          target_oid oid := (select oid from pg_roles where rolname = {{Literal(role)}});
          r record;
        begin
          for r in select n.nspname from pg_namespace n
                   where n.nspname not like 'pg\_%' and n.nspname not in ('information_schema', 'public') and n.nspowner <> target_oid
                     and not exists (select 1 from pg_depend d where d.classid = 'pg_namespace'::regclass and d.objid = n.oid and d.deptype = 'e')
          loop execute format('alter schema %I owner to %I', r.nspname, target); end loop;

          for r in select n.nspname, c.relname, c.relkind from pg_class c join pg_namespace n on n.oid = c.relnamespace
                   where n.nspname not like 'pg\_%' and n.nspname <> 'information_schema' and c.relkind in ('r', 'p', 'v', 'm', 'f') and c.relowner <> target_oid
                     and not exists (select 1 from pg_depend d where d.classid = 'pg_class'::regclass and d.objid = c.oid and d.deptype = 'e')
          loop
            execute format('alter %s %I.%I owner to %I',
              case r.relkind when 'v' then 'view' when 'm' then 'materialized view' when 'f' then 'foreign table' else 'table' end,
              r.nspname, r.relname, target);
          end loop;

          for r in select n.nspname, c.relname from pg_class c join pg_namespace n on n.oid = c.relnamespace
                   where n.nspname not like 'pg\_%' and n.nspname <> 'information_schema' and c.relkind = 'S' and c.relowner <> target_oid
                     and not exists (select 1 from pg_depend d where d.classid = 'pg_class'::regclass and d.objid = c.oid and d.deptype in ('a', 'i', 'e'))
          loop execute format('alter sequence %I.%I owner to %I', r.nspname, r.relname, target); end loop;

          for r in select p.oid::regprocedure as routine from pg_proc p join pg_namespace n on n.oid = p.pronamespace
                   where n.nspname not like 'pg\_%' and n.nspname <> 'information_schema' and p.prokind in ('f', 'p') and p.proowner <> target_oid
                     and not exists (select 1 from pg_depend d where d.classid = 'pg_proc'::regclass and d.objid = p.oid and d.deptype = 'e')
          loop execute format('alter routine %s owner to %I', r.routine, target); end loop;

          for r in select t.oid::regtype as type from pg_type t join pg_namespace n on n.oid = t.typnamespace
                   where n.nspname not like 'pg\_%' and n.nspname <> 'information_schema' and t.typowner <> target_oid
                     and (t.typtype in ('e', 'd', 'r') or (t.typtype = 'c' and exists (select 1 from pg_class c where c.oid = t.typrelid and c.relkind = 'c')))
                     and not exists (select 1 from pg_depend d where d.classid = 'pg_type'::regclass and d.objid = t.oid and d.deptype = 'e')
          loop execute format('alter type %s owner to %I', r.type, target); end loop;
        end
        $own$;
        """;

    /// <summary>
    /// When the configured user is a superuser, moves the platform to a login role without superuser rights
    /// (<c>&lt;user&gt;_app</c>, with a password derived from the superuser's (<see cref="ApplicationPassword"/>),
    /// <c>CREATEDB</c> and <c>CREATEROLE</c>) and returns the connection string
    /// for it; otherwise returns <see langword="null"/>. The role gets the control plane database and everything the
    /// superuser owned in it, the environment databases still owned by the superuser (backups, the recycle bin) and
    /// membership in every environment role. Idempotent: it runs on every start, so a restored or copied cluster is
    /// repaired too.
    /// </summary>
    public async Task<string?> ApplicationRoleAsync(string environmentDatabasePrefix, CancellationToken cancellationToken)
    {
        var configured = new NpgsqlConnectionStringBuilder(adminConnectionString);
        await using var admin = await OpenAsync(new NpgsqlConnectionStringBuilder(adminConnectionString) { Pooling = false }.ConnectionString, cancellationToken);
        var (superuser, version) = await ServerAsync(admin, cancellationToken);
        if (!superuser)
            return null;
        var user = await ScalarAsync(admin, "select current_user", cancellationToken);
        var control = await ScalarAsync(admin, "select current_database()", cancellationToken);
        var role = user + ApplicationRoleSuffix;
        var derived = ApplicationPassword(configured.Password, role);
        var password = derived is null ? "" : $" password {Literal(derived)}";
        var attributes = "login nosuperuser createdb createrole noreplication nobypassrls inherit" + password;
        await ExecuteAsync(admin, await RoleExistsAsync(admin, role, cancellationToken)
            ? $"alter role {Identifier(role)} {attributes}"
            : $"create role {Identifier(role)} {attributes}", cancellationToken);
        await ExecuteAsync(admin, $"alter database {Identifier(control)} owner to {Identifier(role)}", cancellationToken);
        await ExecuteAsync(admin, $"revoke connect, temporary on database {Identifier(control)} from public", cancellationToken);
        await ExecuteAsync(admin, TakeOwnership(role), cancellationToken);

        var owned = new List<string>();
        await using (var databases = new NpgsqlCommand("select datname from pg_database where datdba = (select oid from pg_roles where rolname = current_user) and starts_with(datname, @prefix)", admin))
        {
            databases.Parameters.AddWithValue("prefix", environmentDatabasePrefix);
            await using var reader = await databases.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) owned.Add(reader.GetString(0));
        }
        foreach (var database in owned)
            await ExecuteAsync(admin, $"alter database {Identifier(database)} owner to {Identifier(role)}", cancellationToken);

        var environmentRoles = new List<string>();
        await using (var roles = new NpgsqlCommand("select r.rolname from pg_roles r join pg_shdescription d on d.objoid = r.oid and d.classoid = 'pg_authid'::regclass where d.description = @comment", admin))
        {
            roles.Parameters.AddWithValue("comment", RoleComment);
            await using var reader = await roles.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) environmentRoles.Add(reader.GetString(0));
        }
        foreach (var environmentRole in environmentRoles)
            await ExecuteAsync(admin, version >= 160000
                ? $"grant {Identifier(environmentRole)} to {Identifier(role)} with admin true, inherit true, set true"
                : $"grant {Identifier(environmentRole)} to {Identifier(role)} with admin option", cancellationToken);

        return new NpgsqlConnectionStringBuilder(adminConnectionString) { Username = role, Password = derived }.ConnectionString;
    }

    /// <summary>
    /// The password of the application role: derived from the superuser's with HKDF-SHA256, so it is the same on every
    /// start without being stored anywhere, and whoever learns it (a process that only gets the application role, such as
    /// an environment container) cannot work back to the superuser's. Null when the superuser has no password.
    /// </summary>
    public static string? ApplicationPassword(string? superuserPassword, string role)
        => string.IsNullOrEmpty(superuserPassword) ? null
            : Convert.ToBase64String(HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(superuserPassword), 32,
                info: Encoding.UTF8.GetBytes("dotfoundry:app-role:" + role))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Suffix of the role the platform creates for itself when it is configured with a superuser.</summary>
    public const string ApplicationRoleSuffix = "_app";

    private static async Task<string> ScalarAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return (string)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static async Task<(bool Superuser, int Version)> ServerAsync(NpgsqlConnection admin, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("select rolsuper, current_setting('server_version_num')::int from pg_roles where rolname = current_user", admin);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return (reader.GetBoolean(0), reader.GetInt32(1));
    }

    private static async Task<bool> RoleExistsAsync(NpgsqlConnection admin, string role, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("select 1 from pg_roles where rolname = @role", admin);
        command.Parameters.AddWithValue("role", role);
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    private static async Task<NpgsqlConnection> OpenAsync(string connectionString, CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    // Role and database statements take no parameters: identifiers and literals are quoted here.
    private static string Identifier(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    private static string Literal(string value) => "'" + value.Replace("'", "''") + "'";
}
