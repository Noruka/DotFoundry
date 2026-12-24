using Npgsql;
using static DotFoundry.Data.SqlIdentifiers;

namespace DotFoundry.Runtime.Environments;

/// <summary>What the platform does with whole databases, over a connection to the server.</summary>
internal static class DatabaseServer
{
    private const int CopyAttempts = 5;

    public static async Task<NpgsqlConnection> OpenAsync(string connectionString, CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public static async Task<bool> ExistsAsync(NpgsqlConnection admin, string database, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("select 1 from pg_database where datname = @name", admin);
        command.Parameters.AddWithValue("name", database);
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    /// <summary>
    /// <c>create database … template …</c> needs the source without connections; an environment in a container reconnects
    /// on its own, so the copy closes them and tries again a few times.
    /// </summary>
    public static async Task CopyAsync(NpgsqlConnection admin, string source, string target, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await DisconnectAsync(admin, source, cancellationToken);
            try
            {
                await ExecuteAsync(admin, $"create database {Quote(target)} template {Quote(source)}", cancellationToken);
                return;
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ObjectInUse && attempt < CopyAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), cancellationToken);
            }
        }
    }

    /// <summary>Closes every session on the database that the platform's role may close.</summary>
    public static async Task DisconnectAsync(NpgsqlConnection admin, string database, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("select pg_terminate_backend(pid) from pg_stat_activity where datname = @name and pid <> pg_backend_pid() and usesysid is not null and pg_has_role(usesysid, 'member')", admin);
        command.Parameters.AddWithValue("name", database);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
